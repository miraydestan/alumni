using System.Security.Claims;
using Alumni.Controllers;
using Alumni.Data;
using Alumni.Middleware;
using Alumni.Models;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Alumni.Tests.Media;

public sealed class UserDeletionAndMiddlewareTests
{
    [Fact]
    public async Task AdminDeleteUser_DeletesCloudinaryImageAfterDbDeletion_AndSurvivesCleanupFailure()
    {
        using var db = CreateInMemoryDb();
        var admin = new User { Name = "Admin", Email = "admin@alumni.edu.tr", Role = "Administrator", PasswordHash = "h" };
        var target = new User
        {
            Name = "Member One",
            Email = "member1@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = "h",
            ProfileImageUrl = "https://res.cloudinary.com/test/image/upload/member1.jpg",
            ProfileImagePublicId = "alumni/profile-pictures/user_member1"
        };
        var targetWithFailingCleanup = new User
        {
            Name = "Member Two",
            Email = "member2@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = "h",
            ProfileImageUrl = "https://res.cloudinary.com/test/image/upload/member2.jpg",
            ProfileImagePublicId = "alumni/profile-pictures/user_member2"
        };
        db.Users.AddRange(admin, target, targetWithFailingCleanup);
        await db.SaveChangesAsync();

        var storage = new RecordingImageStorageService();
        var logger = new RecordingLogger<AdminController>();
        var controller = CreateAdminController(db, storage, logger, admin);

        // 1. Successful delete + Cloudinary cleanup
        var result1 = await controller.DeleteUserConfirmed(target.Id);
        Assert.IsType<RedirectToActionResult>(result1);
        Assert.Null(await db.Users.FindAsync(target.Id));
        Assert.Single(storage.DeletedPublicIds, "alumni/profile-pictures/user_member1");

        // 2. Cloudinary deletion throws -> DB deletion must remain committed and no secrets logged
        storage.ExceptionOnDelete = new InvalidOperationException("Cloudinary secret_xyz failure");
        var result2 = await controller.DeleteUserConfirmed(targetWithFailingCleanup.Id);
        Assert.IsType<RedirectToActionResult>(result2);
        Assert.Null(await db.Users.FindAsync(targetWithFailingCleanup.Id));
        Assert.NotNull(controller.TempData["SuccessMessage"]);
        Assert.All(logger.Entries, e => Assert.DoesNotContain("secret_xyz", e.Message));
    }

    [Fact]
    public async Task AdminDeleteUser_DoesNotDeleteSharedCloudinaryAsset()
    {
        using var db = CreateInMemoryDb();
        var admin = new User { Name = "Admin", Email = "admin@alumni.edu.tr", Role = "Administrator", PasswordHash = "h" };
        var userA = new User { Name = "A", Email = "a@alumni.edu.tr", Role = "Alumni", PasswordHash = "h", ProfileImagePublicId = "shared_asset" };
        var userB = new User { Name = "B", Email = "b@alumni.edu.tr", Role = "Alumni", PasswordHash = "h", ProfileImagePublicId = "shared_asset" };
        db.Users.AddRange(admin, userA, userB);
        await db.SaveChangesAsync();

        var storage = new RecordingImageStorageService();
        var controller = CreateAdminController(db, storage, new RecordingLogger<AdminController>(), admin);

        await controller.DeleteUserConfirmed(userA.Id);

        Assert.Null(await db.Users.FindAsync(userA.Id));
        Assert.Empty(storage.DeletedPublicIds);
    }

    [Fact]
    public async Task ApiDeleteUser_DeletesCloudinaryImageAfterDbDeletion_AndSkipsWhenBlockedByDependencies()
    {
        using var db = CreateInMemoryDb();
        var admin = new User { Name = "Admin", Email = "admin@alumni.edu.tr", Role = "Administrator", PasswordHash = "h" };
        var deletable = new User
        {
            Name = "Deletable",
            Email = "deletable@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = "h",
            ProfileImageUrl = "https://res.cloudinary.com/test/image/upload/del.jpg",
            ProfileImagePublicId = "alumni/profile-pictures/user_del"
        };
        var blocked = new User
        {
            Name = "Has Jobs",
            Email = "hasjobs@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = "h",
            ProfileImagePublicId = "alumni/profile-pictures/user_blocked"
        };
        db.Users.AddRange(admin, deletable, blocked);
        await db.SaveChangesAsync();

        db.JobPostings.Add(new JobPosting { UserId = blocked.Id, Title = "Engineer", Company = "Acme" });
        await db.SaveChangesAsync();

        var storage = new RecordingImageStorageService();
        var logger = new RecordingLogger<ApiUserController>();
        var controller = CreateApiUserController(db, storage, logger, admin);

        // 1. Blocked by job posting -> Conflict, image NOT deleted
        var conflictResult = await controller.DeleteUser(blocked.Id);
        Assert.IsType<ConflictObjectResult>(conflictResult);
        Assert.NotNull(await db.Users.FindAsync(blocked.Id));
        Assert.Empty(storage.DeletedPublicIds);

        // 2. Deletable user -> NoContent + Cloudinary image deleted
        var deleteResult = await controller.DeleteUser(deletable.Id);
        Assert.IsType<NoContentResult>(deleteResult);
        Assert.Null(await db.Users.FindAsync(deletable.Id));
        Assert.Single(storage.DeletedPublicIds, "alumni/profile-pictures/user_del");
    }

    [Fact]
    public async Task ApiDeleteUser_SurvivesCloudinaryCleanupFailure()
    {
        using var db = CreateInMemoryDb();
        var admin = new User { Name = "Admin", Email = "admin@alumni.edu.tr", Role = "Administrator", PasswordHash = "h" };
        var target = new User
        {
            Name = "Target",
            Email = "target@alumni.edu.tr",
            Role = "Student",
            PasswordHash = "h",
            ProfileImagePublicId = "alumni/profile-pictures/user_target"
        };
        db.Users.AddRange(admin, target);
        await db.SaveChangesAsync();

        var storage = new RecordingImageStorageService
        {
            ExceptionOnDelete = new InvalidOperationException("Cloudinary api_secret_123 error")
        };
        var logger = new RecordingLogger<ApiUserController>();
        var controller = CreateApiUserController(db, storage, logger, admin);

        var result = await controller.DeleteUser(target.Id);

        Assert.IsType<NoContentResult>(result);
        Assert.Null(await db.Users.FindAsync(target.Id));
        Assert.All(logger.Entries, e => Assert.DoesNotContain("api_secret_123", e.Message));
    }

    [Fact]
    public async Task ServerErrorGuardianMiddleware_TreatsClientAbortedCancellationAs499_WithoutErrorLog()
    {
        var logger = new RecordingLogger<ServerErrorGuardianMiddleware>();
        using var cts = new CancellationTokenSource();

        var middleware = new ServerErrorGuardianMiddleware(
            next: _ =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            },
            logger);

        var context = new DefaultHttpContext
        {
            RequestAborted = cts.Token
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/Account/EditProfile";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(499, context.Response.StatusCode);
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Error);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Debug);
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Fact]
    public async Task ServerErrorGuardianMiddleware_StillLogs500ForNonClientCancellationAndServerExceptions()
    {
        var logger = new RecordingLogger<ServerErrorGuardianMiddleware>();

        var middleware = new ServerErrorGuardianMiddleware(
            next: _ => throw new TaskCanceledException("Internal outbound timeout"),
            logger);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/Account/EditProfile";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error);
    }

    private static AlumniDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<AlumniDbContext>()
            .UseInMemoryDatabase($"AlumniAuditFixTests_{Guid.NewGuid():N}")
            .Options;
        return new AlumniDbContext(options);
    }

    private static AdminController CreateAdminController(
        AlumniDbContext db,
        IImageStorageService storage,
        ILogger<AdminController> logger,
        User admin)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUrlHelperFactory, UrlHelperFactory>();
        var provider = services.BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = provider,
            User = CreatePrincipal(admin)
        };

        return new AdminController(
            db,
            new PasswordHasher<User>(),
            new NoOpEmailSender(),
            storage,
            logger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext,
                RouteData = new RouteData()
            },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };
    }

    private static ApiUserController CreateApiUserController(
        AlumniDbContext db,
        IImageStorageService storage,
        ILogger<ApiUserController> logger,
        User admin)
    {
        var config = new ConfigurationBuilder().Build();
        var httpContext = new DefaultHttpContext { User = CreatePrincipal(admin) };

        return new ApiUserController(
            db,
            new PasswordHasher<User>(),
            config,
            storage,
            logger)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static ClaimsPrincipal CreatePrincipal(User user) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Name),
            new Claim(ClaimTypes.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role)
        ], "Cookies"));

    private sealed class RecordingImageStorageService : IImageStorageService
    {
        public List<string> DeletedPublicIds { get; } = [];
        public Exception? ExceptionOnDelete { get; set; }

        public Task<ProfileImageUploadResult> UploadProfileImageAsync(
            IFormFile file,
            int userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileImageUploadResult("id", "https://res.cloudinary.com/demo/image/upload/id.jpg"));

        public Task<bool> DeleteImageAsync(string publicId, CancellationToken cancellationToken = default)
        {
            if (ExceptionOnDelete is not null)
            {
                throw ExceptionOnDelete;
            }

            DeletedPublicIds.Add(publicId);
            return Task.FromResult(true);
        }
    }

    private sealed class NoOpEmailSender : IEmailSender
    {
        public Task SendEmailAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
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
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
