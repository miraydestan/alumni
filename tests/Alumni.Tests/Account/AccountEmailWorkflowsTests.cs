using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Alumni.Controllers;
using Alumni.Data;
using Alumni.Models;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Alumni.Tests.Account;

public sealed class AccountEmailWorkflowsTests
{
    [Fact]
    public void PostAccountActions_HaveValidateAntiForgeryTokenAttribute()
    {
        var postMethods = typeof(AccountController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<HttpPostAttribute>() is not null)
            .ToList();

        Assert.Contains(postMethods, m => m.Name == nameof(AccountController.Register));
        Assert.Contains(postMethods, m => m.Name == nameof(AccountController.ResendVerification));
        Assert.Contains(postMethods, m => m.Name == nameof(AccountController.ForgotPassword));
        Assert.Contains(postMethods, m => m.Name == nameof(AccountController.ResetPassword));

        foreach (var method in postMethods)
        {
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
    }

    [Fact]
    public async Task Register_CreatesUnverifiedUser_StoresHashedToken_AndSendsVerificationEmail()
    {
        using var db = CreateInMemoryDb();
        var emailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AccountController>();
        var controller = CreateController(db, emailSender, logger, isDevelopment: true);

        var model = new RegisterViewModel
        {
            Name = "Ada Lovelace",
            Email = "ada@alumni.edu.tr",
            Password = "Password123!",
            ConfirmPassword = "Password123!",
            UserType = "Alumni"
        };

        var result = await controller.Register(model);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AccountController.Login), redirect.ActionName);
        Assert.NotNull(controller.TempData["SuccessMessage"]);

        var user = await db.Users.SingleAsync(u => u.Email == "ada@alumni.edu.tr");
        Assert.False(user.IsEmailVerified);

        Assert.Equal(1, emailSender.CallCount);
        Assert.Equal("ada@alumni.edu.tr", emailSender.LastToEmail);
        Assert.Equal(AccountEmailTemplates.EmailVerificationSubject, emailSender.LastSubject);
        Assert.NotNull(emailSender.LastHtmlBody);

        var rawToken = ExtractTokenFromHtml(emailSender.LastHtmlBody!, "VerifyEmail");
        Assert.False(string.IsNullOrWhiteSpace(rawToken));

        var storedToken = await db.UserTokens.SingleAsync(t => t.UserId == user.Id);
        Assert.Equal(UserTokenPurposes.EmailVerification, storedToken.Purpose);
        Assert.NotEqual(rawToken, storedToken.TokenHash);
        Assert.Equal(UserToken.ComputeTokenHash(rawToken), storedToken.TokenHash);
        Assert.Null(storedToken.UsedAtUtc);
        Assert.True(storedToken.ExpiresAtUtc > DateTime.UtcNow.AddHours(23));

        // Raw token must never appear in logs
        Assert.All(logger.Messages, msg => Assert.DoesNotContain(rawToken, msg));
    }

    [Fact]
    public async Task Login_BlocksUnverifiedUserOnlyAfterPasswordCheck_AndAllowsAfterVerification()
    {
        using var db = CreateInMemoryDb();
        var emailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AccountController>();
        var authService = new FakeAuthenticationService();
        var controller = CreateController(db, emailSender, logger, isDevelopment: true, authService: authService);

        await controller.Register(new RegisterViewModel
        {
            Name = "Grace Hopper",
            Email = "grace@alumni.edu.tr",
            Password = "Password123!",
            ConfirmPassword = "Password123!",
            UserType = "Alumni"
        });

        var rawToken = ExtractTokenFromHtml(emailSender.LastHtmlBody!, "VerifyEmail");

        // 1. Wrong password on unverified user -> generic invalid credentials (no enumeration)
        var wrongPassResult = await controller.Login(new LoginViewModel
        {
            Email = "grace@alumni.edu.tr",
            Password = "WrongPassword!"
        });
        Assert.IsType<ViewResult>(wrongPassResult);
        Assert.Null(controller.ViewData["ShowResendVerification"]);
        Assert.Equal(0, authService.SignInCallCount);

        // 2. Right password on unverified user -> blocked with verification prompt
        controller.ModelState.Clear();
        var unverifiedResult = await controller.Login(new LoginViewModel
        {
            Email = "grace@alumni.edu.tr",
            Password = "Password123!"
        });
        Assert.IsType<ViewResult>(unverifiedResult);
        Assert.Equal(true, controller.ViewData["ShowResendVerification"]);
        Assert.Equal(0, authService.SignInCallCount);

        // 3. Verify email with valid token -> succeeds
        var verifyResult = await controller.VerifyEmail(rawToken);
        var verifyView = Assert.IsType<ViewResult>(verifyResult);
        var verifyModel = Assert.IsType<VerifyEmailResultViewModel>(verifyView.Model);
        Assert.True(verifyModel.Succeeded);

        // 4. Reusing the same verification token -> rejected
        var reuseResult = await controller.VerifyEmail(rawToken);
        var reuseView = Assert.IsType<ViewResult>(reuseResult);
        var reuseModel = Assert.IsType<VerifyEmailResultViewModel>(reuseView.Model);
        Assert.False(reuseModel.Succeeded);

        // 5. Login after verification -> succeeds and signs in
        controller.ModelState.Clear();
        var loginResult = await controller.Login(new LoginViewModel
        {
            Email = "grace@alumni.edu.tr",
            Password = "Password123!"
        });
        Assert.IsType<RedirectToActionResult>(loginResult);
        Assert.Equal(1, authService.SignInCallCount);
    }

    [Fact]
    public async Task VerifyEmail_RejectsExpiredInvalidAndWrongPurposeTokens()
    {
        using var db = CreateInMemoryDb();
        var user = new User
        {
            Name = "Alan Turing",
            Email = "alan@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = new PasswordHasher<User>().HashPassword(null!, "Password123!"),
            IsEmailVerified = false
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var expiredRaw = UserToken.GenerateRawToken();
        db.UserTokens.Add(new UserToken
        {
            UserId = user.Id,
            Purpose = UserTokenPurposes.EmailVerification,
            TokenHash = UserToken.ComputeTokenHash(expiredRaw),
            CreatedAtUtc = DateTime.UtcNow.AddHours(-25),
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1)
        });

        var resetRaw = UserToken.GenerateRawToken();
        db.UserTokens.Add(new UserToken
        {
            UserId = user.Id,
            Purpose = UserTokenPurposes.PasswordReset,
            TokenHash = UserToken.ComputeTokenHash(resetRaw),
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(30)
        });
        await db.SaveChangesAsync();

        var controller = CreateController(db, new FakeEmailSender(), new RecordingLogger<AccountController>(), isDevelopment: true);

        // Expired token
        var expiredView = Assert.IsType<ViewResult>(await controller.VerifyEmail(expiredRaw));
        var expiredVm = Assert.IsType<VerifyEmailResultViewModel>(expiredView.Model);
        Assert.False(expiredVm.Succeeded);
        Assert.True(expiredVm.IsExpired);

        // Invalid token
        var invalidView = Assert.IsType<ViewResult>(await controller.VerifyEmail("nonexistent_token_123"));
        var invalidVm = Assert.IsType<VerifyEmailResultViewModel>(invalidView.Model);
        Assert.False(invalidVm.Succeeded);
        Assert.False(invalidVm.IsExpired);

        // Cross-purpose (password reset token used for email verification)
        var crossPurposeView = Assert.IsType<ViewResult>(await controller.VerifyEmail(resetRaw));
        var crossPurposeVm = Assert.IsType<VerifyEmailResultViewModel>(crossPurposeView.Model);
        Assert.False(crossPurposeVm.Succeeded);

        var reloadedUser = await db.Users.FindAsync(user.Id);
        Assert.False(reloadedUser!.IsEmailVerified);
    }

    [Fact]
    public async Task ResendVerification_InvalidatesOldToken_AndProtectsAgainstAccountEnumeration()
    {
        using var db = CreateInMemoryDb();
        var emailSender = new FakeEmailSender();
        var controller = CreateController(db, emailSender, new RecordingLogger<AccountController>(), isDevelopment: true);

        await controller.Register(new RegisterViewModel
        {
            Name = "Katherine Johnson",
            Email = "katherine@alumni.edu.tr",
            Password = "Password123!",
            ConfirmPassword = "Password123!",
            UserType = "Student"
        });

        var firstToken = ExtractTokenFromHtml(emailSender.LastHtmlBody!, "VerifyEmail");

        // Resend for unverified user
        await controller.ResendVerification(new ResendVerificationViewModel { Email = "katherine@alumni.edu.tr" });
        var resendMessageForExisting = controller.TempData["SuccessMessage"] as string;
        Assert.Equal(2, emailSender.CallCount);
        var secondToken = ExtractTokenFromHtml(emailSender.LastHtmlBody!, "VerifyEmail");
        Assert.NotEqual(firstToken, secondToken);

        // Old token must now be invalidated
        var oldTokenView = Assert.IsType<ViewResult>(await controller.VerifyEmail(firstToken));
        Assert.False(Assert.IsType<VerifyEmailResultViewModel>(oldTokenView.Model).Succeeded);

        // Resend for nonexistent email returns exact same message and sends no email
        controller.TempData.Clear();
        await controller.ResendVerification(new ResendVerificationViewModel { Email = "does.not.exist@alumni.edu.tr" });
        Assert.Equal(resendMessageForExisting, controller.TempData["SuccessMessage"] as string);
        Assert.Equal(2, emailSender.CallCount);

        // New token verifies the user
        var newTokenView = Assert.IsType<ViewResult>(await controller.VerifyEmail(secondToken));
        Assert.True(Assert.IsType<VerifyEmailResultViewModel>(newTokenView.Model).Succeeded);
    }

    [Fact]
    public async Task ForgotAndResetPassword_FullLifecycle_SingleUse_HttpsInProduction_AndNoEnumeration()
    {
        using var db = CreateInMemoryDb();
        var hasher = new PasswordHasher<User>();
        var user = new User
        {
            Name = "Margaret Hamilton",
            Email = "margaret@alumni.edu.tr",
            Role = "Alumni",
            IsEmailVerified = true
        };
        user.PasswordHash = hasher.HashPassword(user, "OldPassword123!");
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var emailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AccountController>();
        // Simulate Production to verify HTTPS link enforcement
        var controller = CreateController(db, emailSender, logger, isDevelopment: false);

        // 1. Unknown email -> no email sent, generic success message
        await controller.ForgotPassword(new ForgotPasswordViewModel { Email = "unknown@alumni.edu.tr" });
        var unknownMessage = controller.TempData["SuccessMessage"] as string;
        Assert.Equal(0, emailSender.CallCount);
        Assert.NotNull(unknownMessage);

        // 2. Registered email -> sends reset email with HTTPS link, identical UI message, no password in email
        controller.TempData.Clear();
        await controller.ForgotPassword(new ForgotPasswordViewModel { Email = "margaret@alumni.edu.tr" });
        Assert.Equal(unknownMessage, controller.TempData["SuccessMessage"] as string);
        Assert.Equal(1, emailSender.CallCount);
        Assert.Equal("margaret@alumni.edu.tr", emailSender.LastToEmail);
        Assert.Equal(AccountEmailTemplates.PasswordResetSubject, emailSender.LastSubject);
        Assert.Contains("https://", emailSender.LastHtmlBody!);
        Assert.DoesNotContain("OldPassword123!", emailSender.LastHtmlBody!);

        var rawResetToken = ExtractTokenFromHtml(emailSender.LastHtmlBody!, "ResetPassword");
        Assert.False(string.IsNullOrWhiteSpace(rawResetToken));
        Assert.All(logger.Messages, msg => Assert.DoesNotContain(rawResetToken, msg));

        // 3. GET ResetPassword with valid token -> renders form
        var getView = Assert.IsType<ViewResult>(await controller.ResetPassword(rawResetToken));
        var getVm = Assert.IsType<ResetPasswordViewModel>(getView.Model);
        Assert.True(getVm.IsTokenValid);
        Assert.Equal(rawResetToken, getVm.Token);

        // 4. POST ResetPassword -> updates password hash and invalidates token
        var postResult = await controller.ResetPassword(new ResetPasswordViewModel
        {
            Token = rawResetToken,
            NewPassword = "NewStrongPassword456!",
            ConfirmPassword = "NewStrongPassword456!"
        });
        var redirect = Assert.IsType<RedirectToActionResult>(postResult);
        Assert.Equal(nameof(AccountController.Login), redirect.ActionName);

        var updatedUser = await db.Users.FindAsync(user.Id);
        Assert.Equal(
            PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(updatedUser!, updatedUser!.PasswordHash, "NewStrongPassword456!"));
        Assert.Equal(
            PasswordVerificationResult.Failed,
            hasher.VerifyHashedPassword(updatedUser, updatedUser.PasswordHash, "OldPassword123!"));

        // 5. Reusing reset token must be rejected and must not change password
        var reuseGet = Assert.IsType<ViewResult>(await controller.ResetPassword(rawResetToken));
        Assert.False(Assert.IsType<ResetPasswordViewModel>(reuseGet.Model).IsTokenValid);

        var reusePost = Assert.IsType<ViewResult>(await controller.ResetPassword(new ResetPasswordViewModel
        {
            Token = rawResetToken,
            NewPassword = "HijackPassword789!",
            ConfirmPassword = "HijackPassword789!"
        }));
        Assert.False(Assert.IsType<ResetPasswordViewModel>(reusePost.Model).IsTokenValid);

        var finalUser = await db.Users.FindAsync(user.Id);
        Assert.Equal(
            PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(finalUser!, finalUser!.PasswordHash, "NewStrongPassword456!"));
    }

    [Fact]
    public async Task ResetPassword_RejectsExpiredInvalidAndVerificationTokens()
    {
        using var db = CreateInMemoryDb();
        var hasher = new PasswordHasher<User>();
        var user = new User
        {
            Name = "Existing User",
            Email = "existing@alumni.edu.tr",
            Role = "Alumni",
            IsEmailVerified = true
        };
        user.PasswordHash = hasher.HashPassword(user, "OriginalPass123!");
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var expiredResetRaw = UserToken.GenerateRawToken();
        db.UserTokens.Add(new UserToken
        {
            UserId = user.Id,
            Purpose = UserTokenPurposes.PasswordReset,
            TokenHash = UserToken.ComputeTokenHash(expiredResetRaw),
            CreatedAtUtc = DateTime.UtcNow.AddHours(-2),
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5)
        });

        var verificationRaw = UserToken.GenerateRawToken();
        db.UserTokens.Add(new UserToken
        {
            UserId = user.Id,
            Purpose = UserTokenPurposes.EmailVerification,
            TokenHash = UserToken.ComputeTokenHash(verificationRaw),
            CreatedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddHours(24)
        });
        await db.SaveChangesAsync();

        var controller = CreateController(db, new FakeEmailSender(), new RecordingLogger<AccountController>(), isDevelopment: true);

        foreach (var badToken in new[] { expiredResetRaw, "invalid_token", verificationRaw, "" })
        {
            var view = Assert.IsType<ViewResult>(await controller.ResetPassword(new ResetPasswordViewModel
            {
                Token = badToken,
                NewPassword = "ShouldNotApply999!",
                ConfirmPassword = "ShouldNotApply999!"
            }));
            Assert.False(Assert.IsType<ResetPasswordViewModel>(view.Model).IsTokenValid);
        }

        var reloaded = await db.Users.FindAsync(user.Id);
        Assert.Equal(
            PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(reloaded!, reloaded!.PasswordHash, "OriginalPass123!"));
    }

    [Fact]
    public async Task ExistingVerifiedUser_CanStillSignInNormally()
    {
        using var db = CreateInMemoryDb();
        var hasher = new PasswordHasher<User>();
        var seededAdmin = new User
        {
            Name = "System Administrator",
            Email = "admin@alumni.edu.tr",
            Role = "Administrator"
            // IsEmailVerified defaults to true
        };
        seededAdmin.PasswordHash = hasher.HashPassword(seededAdmin, "Admin2026!");
        db.Users.Add(seededAdmin);
        await db.SaveChangesAsync();

        var authService = new FakeAuthenticationService();
        var controller = CreateController(
            db,
            new FakeEmailSender(),
            new RecordingLogger<AccountController>(),
            isDevelopment: true,
            authService: authService);

        var result = await controller.Login(new LoginViewModel
        {
            Email = "admin@alumni.edu.tr",
            Password = "Admin2026!"
        });

        Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(1, authService.SignInCallCount);
    }

    private static string ExtractTokenFromHtml(string html, string expectedAction)
    {
        var match = Regex.Match(html, $@"/{expectedAction}\?token=([^""'&\s<]+)", RegexOptions.IgnoreCase);
        Assert.True(match.Success, $"Expected /{expectedAction}?token=... link in email HTML.");
        return WebUtility.UrlDecode(WebUtility.HtmlDecode(match.Groups[1].Value));
    }

    private static AlumniDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<AlumniDbContext>()
            .UseInMemoryDatabase($"AlumniAccountTests_{Guid.NewGuid():N}")
            .Options;
        return new AlumniDbContext(options);
    }

    private static AccountController CreateController(
        AlumniDbContext db,
        IEmailSender emailSender,
        ILogger<AccountController> logger,
        bool isDevelopment,
        FakeAuthenticationService? authService = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Admin:Email"] = "admin@alumni.edu.tr"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IAuthenticationService>(authService ?? new FakeAuthenticationService());
        services.AddSingleton<IUrlHelperFactory, UrlHelperFactory>();
        var serviceProvider = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider
        };
        httpContext.Request.Scheme = "http";
        httpContext.Request.Host = new HostString("localhost", 5067);

        var env = new FakeWebHostEnvironment
        {
            EnvironmentName = isDevelopment ? "Development" : "Production"
        };

        var controller = new AccountController(
            db,
            new PasswordHasher<User>(),
            config,
            emailSender,
            new NoOpImageStorageService(),
            env,
            logger)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider()),
            Url = new FakeUrlHelper(httpContext)
        };

        return controller;
    }

    private sealed class FakeEmailSender : IEmailSender
    {
        public int CallCount { get; private set; }
        public string? LastToEmail { get; private set; }
        public string? LastSubject { get; private set; }
        public string? LastHtmlBody { get; private set; }

        public Task SendEmailAsync(
            string toEmail,
            string subject,
            string htmlBody,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastToEmail = toEmail;
            LastSubject = subject;
            LastHtmlBody = htmlBody;
            return Task.CompletedTask;
        }
    }

    private sealed class NoOpImageStorageService : IImageStorageService
    {
        public Task<ProfileImageUploadResult> UploadProfileImageAsync(
            IFormFile file,
            int userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileImageUploadResult("noop_id", "https://res.cloudinary.com/demo/image/upload/noop.jpg"));

        public Task<bool> DeleteImageAsync(string publicId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class FakeAuthenticationService : IAuthenticationService
    {
        public int SignInCallCount { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties)
        {
            SignInCallCount++;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;
    }

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "Alumni";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeUrlHelper : IUrlHelper
    {
        private readonly HttpContext _httpContext;

        public FakeUrlHelper(HttpContext httpContext)
        {
            _httpContext = httpContext;
            ActionContext = new ActionContext(httpContext, new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        }

        public ActionContext ActionContext { get; }

        public string? Action(UrlActionContext actionContext)
        {
            var tokenProp = actionContext.Values?.GetType().GetProperty("token")?.GetValue(actionContext.Values)?.ToString();
            var path = $"/{actionContext.Controller}/{actionContext.Action}"
                + (string.IsNullOrEmpty(tokenProp) ? string.Empty : $"?token={Uri.EscapeDataString(tokenProp)}");

            if (!string.IsNullOrWhiteSpace(actionContext.Protocol))
            {
                var host = _httpContext.Request.Host.HasValue ? _httpContext.Request.Host.Value : "localhost";
                return $"{actionContext.Protocol}://{host}{path}";
            }

            return path;
        }

        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => !string.IsNullOrEmpty(url) && url.StartsWith('/');
        public string? Link(string? routeName, object? values) => null;
        public string? RouteUrl(UrlRouteContext routeContext) => null;
    }

    private sealed class InMemoryTempDataProvider : ITempDataProvider
    {
        private IDictionary<string, object> _data = new Dictionary<string, object>();

        public IDictionary<string, object> LoadTempData(HttpContext context) => _data;
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) =>
            _data = new Dictionary<string, object>(values);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
