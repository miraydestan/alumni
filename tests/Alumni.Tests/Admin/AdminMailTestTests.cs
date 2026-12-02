using System.Reflection;
using System.Security.Claims;
using Alumni.Controllers;
using Alumni.Data;
using Alumni.Models;
using Alumni.Models.Admin;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Alumni.Tests.Admin;

public sealed class AdminMailTestTests
{
    [Fact]
    public void AdminController_RequiresAdministratorRole_AndProtectsSendTestEmailWithPostAndAntiForgery()
    {
        var controllerAuthorize = typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(controllerAuthorize);
        Assert.Equal("Administrator", controllerAuthorize!.Roles);

        var getMethod = typeof(AdminController).GetMethod(nameof(AdminController.MailTest));
        Assert.NotNull(getMethod);
        Assert.Null(getMethod!.GetCustomAttribute<AllowAnonymousAttribute>());
        var httpGet = getMethod.GetCustomAttribute<HttpGetAttribute>();
        Assert.NotNull(httpGet);
        Assert.Equal("MailTest", httpGet!.Template);

        var postMethod = typeof(AdminController).GetMethod(nameof(AdminController.SendTestEmail));
        Assert.NotNull(postMethod);
        Assert.Null(postMethod!.GetCustomAttribute<AllowAnonymousAttribute>());

        var httpPost = postMethod.GetCustomAttribute<HttpPostAttribute>();
        Assert.NotNull(httpPost);
        Assert.Equal("MailTest", httpPost!.Template);

        var antiForgery = postMethod.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>();
        Assert.NotNull(antiForgery);

        // Ensure no arbitrary recipient string parameter is accepted from form input
        var parameters = postMethod.GetParameters();
        Assert.All(parameters, p => Assert.NotEqual(typeof(string), p.ParameterType));
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, "Student", false)]
    [InlineData(true, "Alumni", false)]
    [InlineData(true, "Administrator", true)]
    public async Task AuthorizationPolicy_AllowsOnlyAuthenticatedAdministrators(
        bool isAuthenticated,
        string? role,
        bool expectedSucceeded)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization();

        using var provider = services.BuildServiceProvider();
        var authService = provider.GetRequiredService<IAuthorizationService>();

        var authorizeAttr = typeof(AdminController).GetCustomAttribute<AuthorizeAttribute>()!;
        var policy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireRole(authorizeAttr.Roles!.Split(','))
            .Build();

        var claims = new List<Claim>();
        if (role is not null)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var identity = isAuthenticated
            ? new ClaimsIdentity(claims, "Cookies")
            : new ClaimsIdentity();
        var principal = new ClaimsPrincipal(identity);

        var result = await authService.AuthorizeAsync(principal, null, policy);

        Assert.Equal(expectedSucceeded, result.Succeeded);
    }

    [Fact]
    public async Task MailTest_Get_DisplaysAuthenticatedAdministratorEmail()
    {
        var fakeEmailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AdminController>();
        using var db = CreateDummyDbContext();
        var controller = CreateController(
            db,
            fakeEmailSender,
            logger,
            CreateAdminPrincipal("System Administrator", "admin@alumni.edu.tr"));

        var result = await controller.MailTest();

        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<AdminMailTestViewModel>(viewResult.Model);
        Assert.Equal("System Administrator", model.AdministratorName);
        Assert.Equal("admin@alumni.edu.tr", model.RecipientEmail);
        Assert.True(model.HasValidRecipientEmail);
        Assert.Equal(0, fakeEmailSender.CallCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-valid-email")]
    public async Task MailTest_Get_HandlesMissingOrInvalidEmailClaimSafely(string? emailClaim)
    {
        var fakeEmailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AdminController>();
        using var db = CreateDummyDbContext();
        var controller = CreateController(
            db,
            fakeEmailSender,
            logger,
            CreateAdminPrincipal("System Administrator", emailClaim));

        var result = await controller.MailTest();

        var viewResult = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<AdminMailTestViewModel>(viewResult.Model);
        Assert.False(model.HasValidRecipientEmail);
        Assert.Equal(string.Empty, model.RecipientEmail);
    }

    [Fact]
    public async Task SendTestEmail_SendsHtmlEmailToAuthenticatedAdmin_AndSetsSuccessMessage()
    {
        var fakeEmailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AdminController>();
        using var db = CreateDummyDbContext();
        var controller = CreateController(
            db,
            fakeEmailSender,
            logger,
            CreateAdminPrincipal("System <Admin>", "admin@alumni.edu.tr"));

        var result = await controller.SendTestEmail(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AdminController.MailTest), redirect.ActionName);

        Assert.Equal(1, fakeEmailSender.CallCount);
        Assert.Equal("admin@alumni.edu.tr", fakeEmailSender.LastToEmail);
        Assert.Equal("Alumni System – Mailtrap Test Email", fakeEmailSender.LastSubject);
        Assert.NotNull(fakeEmailSender.LastHtmlBody);
        Assert.Contains("Alumni Tracking System", fakeEmailSender.LastHtmlBody!);
        Assert.Contains("System &lt;Admin&gt;", fakeEmailSender.LastHtmlBody!);
        Assert.Contains("Initiated at:", fakeEmailSender.LastHtmlBody!);
        Assert.Contains("UTC", fakeEmailSender.LastHtmlBody!);

        Assert.Equal(
            "Test email sent successfully. Please check your Mailtrap Inbox.",
            controller.TempData["SuccessMessage"]);
        Assert.Null(controller.TempData["ErrorMessage"]);

        Assert.All(logger.Messages, msg => Assert.DoesNotContain("<!DOCTYPE html>", msg));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid-email")]
    public async Task SendTestEmail_WhenEmailClaimMissingOrInvalid_DoesNotCallEmailSender_AndSetsFriendlyError(string? emailClaim)
    {
        var fakeEmailSender = new FakeEmailSender();
        var logger = new RecordingLogger<AdminController>();
        using var db = CreateDummyDbContext();
        var controller = CreateController(
            db,
            fakeEmailSender,
            logger,
            CreateAdminPrincipal("System Administrator", emailClaim));

        var result = await controller.SendTestEmail(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AdminController.MailTest), redirect.ActionName);
        Assert.Equal(0, fakeEmailSender.CallCount);
        Assert.Null(controller.TempData["SuccessMessage"]);
        Assert.NotNull(controller.TempData["ErrorMessage"]);
    }

    [Fact]
    public async Task SendTestEmail_WhenEmailSenderFails_SetsFriendlyError_WithoutExposingExceptionDetailsOrSecrets()
    {
        var fakeEmailSender = new FakeEmailSender
        {
            ExceptionToThrow = new InvalidOperationException("Internal SMTP error: secret_password_xyz")
        };
        var logger = new RecordingLogger<AdminController>();
        using var db = CreateDummyDbContext();
        var controller = CreateController(
            db,
            fakeEmailSender,
            logger,
            CreateAdminPrincipal("System Administrator", "admin@alumni.edu.tr"));

        var result = await controller.SendTestEmail(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(nameof(AdminController.MailTest), redirect.ActionName);
        Assert.Equal(1, fakeEmailSender.CallCount);

        var errorMessage = controller.TempData["ErrorMessage"] as string;
        Assert.Equal("Unable to send the test email. Please check the mailing configuration.", errorMessage);
        Assert.DoesNotContain("secret_password_xyz", errorMessage!);
        Assert.DoesNotContain("Internal SMTP error", errorMessage!);
        Assert.Null(controller.TempData["SuccessMessage"]);

        Assert.All(logger.Messages, msg => Assert.DoesNotContain("secret_password_xyz", msg));
    }

    [Fact]
    public void NoDuplicateEmailSenderImplementations_ExistInAlumniAssembly()
    {
        var implementations = typeof(AdminController).Assembly
            .GetTypes()
            .Where(t => typeof(IEmailSender).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)
            .ToList();

        var singleImpl = Assert.Single(implementations);
        Assert.Equal(typeof(SmtpEmailSender), singleImpl);

        var ctor = typeof(AdminController).GetConstructors().Single();
        Assert.Contains(ctor.GetParameters(), p => p.ParameterType == typeof(IEmailSender));
    }

    private static AlumniDbContext CreateDummyDbContext()
    {
        var options = new DbContextOptionsBuilder<AlumniDbContext>()
            .UseNpgsql("Host=localhost;Database=unused_test_db;Username=unused")
            .Options;
        return new AlumniDbContext(options);
    }

    private static ClaimsPrincipal CreateAdminPrincipal(string name, string? email)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Role, "Administrator")
        };

        if (email is not null)
        {
            claims.Add(new Claim(ClaimTypes.Email, email));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies"));
    }

    private static AdminController CreateController(
        AlumniDbContext db,
        IEmailSender emailSender,
        ILogger<AdminController> logger,
        ClaimsPrincipal user)
    {
        var httpContext = new DefaultHttpContext { User = user };
        var controller = new AdminController(db, new PasswordHasher<User>(), emailSender, new NoOpImageStorageService(), logger)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };
        return controller;
    }

    private sealed class FakeEmailSender : IEmailSender
    {
        public int CallCount { get; private set; }
        public string? LastToEmail { get; private set; }
        public string? LastSubject { get; private set; }
        public string? LastHtmlBody { get; private set; }
        public Exception? ExceptionToThrow { get; set; }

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

            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class NoOpImageStorageService : IImageStorageService
    {
        public Task<ProfileImageUploadResult> UploadProfileImageAsync(
            IFormFile file,
            int userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileImageUploadResult("noop", "https://res.cloudinary.com/demo/image/upload/noop.jpg"));

        public Task<bool> DeleteImageAsync(string publicId, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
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

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
