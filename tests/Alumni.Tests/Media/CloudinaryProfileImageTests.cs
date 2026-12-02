using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using Alumni.Controllers;
using Alumni.Data;
using Alumni.Models;
using Alumni.OutServices.Mailing;
using Alumni.OutServices.Media;
using CloudinaryDotNet.Actions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Alumni.Tests.Media;

public sealed class CloudinaryProfileImageTests
{
    private static readonly byte[] ValidJpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0xFF, 0xD9];
    private static readonly byte[] ValidPngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] ValidWebpBytes = [0x52, 0x49, 0x46, 0x46, 0x1A, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50, 0x56, 0x50, 0x38, 0x20];

    [Theory]
    [InlineData("photo.jpg", "jpeg")]
    [InlineData("photo.JPEG", "jpeg")]
    [InlineData("avatar.png", "png")]
    [InlineData("portrait.webp", "webp")]
    public async Task Validation_AcceptsValidJpegPngWebp_AndGeneratesServerSideFilename(
        string clientFileName,
        string expectedFormat)
    {
        var bytes = expectedFormat switch
        {
            "jpeg" => ValidJpegBytes,
            "png" => ValidPngBytes,
            "webp" => ValidWebpBytes,
            _ => throw new InvalidOperationException()
        };

        // Intentionally pass a wrong client Content-Type to verify validation trusts bytes, not MIME header
        var formFile = CreateFormFile(bytes, $"../../evil/{clientFileName}", "application/octet-stream");

        var validated = await ProfileImageValidation.ValidateAsync(formFile, CloudinaryOptions.DefaultMaxFileSizeBytes);

        Assert.Equal(expectedFormat, validated.DetectedFormat);
        Assert.StartsWith("avatar_", validated.SafeFileName);
        Assert.DoesNotContain("evil", validated.SafeFileName);
        Assert.DoesNotContain("..", validated.SafeFileName);
    }

    [Theory]
    [InlineData("malicious.svg", "<svg><script>alert(1)</script></svg>")]
    [InlineData("script.html", "<html><body>hello</body></html>")]
    [InlineData("image.gif", "GIF89a0000000000")]
    [InlineData("fake.png", "<html>not actually a png image</html>")]
    [InlineData("fake.jpg", "not a jpeg payload at all")]
    [InlineData("fake.webp", "RIFF1234AVI not webp")]
    public async Task Validation_RejectsInvalidExtensionsAndSpoofedContent(string fileName, string contentText)
    {
        var formFile = CreateFormFile(Encoding.UTF8.GetBytes(contentText), fileName, "image/png");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProfileImageValidation.ValidateAsync(formFile, CloudinaryOptions.DefaultMaxFileSizeBytes));
    }

    [Fact]
    public async Task Validation_RejectsExtensionAndContentMismatch()
    {
        // Valid JPEG bytes disguised with .png extension must be rejected
        var formFile = CreateFormFile(ValidJpegBytes, "spoofed.png", "image/png");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ProfileImageValidation.ValidateAsync(formFile, CloudinaryOptions.DefaultMaxFileSizeBytes));
    }

    [Fact]
    public async Task Validation_RejectsFilesExceedingMaxUploadSize()
    {
        var oversized = new byte[1024 * 60];
        Array.Copy(ValidPngBytes, oversized, ValidPngBytes.Length);
        var formFile = CreateFormFile(oversized, "large.png", "image/png");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            ProfileImageValidation.ValidateAsync(formFile, maxFileSizeBytes: 1024 * 50));

        Assert.Contains("must not exceed", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CloudinaryService_UploadsValidImage_AndHidesSecretsFromLogs()
    {
        ImageUploadParams? capturedParams = null;
        var logger = new RecordingLogger<CloudinaryImageStorageService>();
        var options = Options.Create(new CloudinaryOptions
        {
            CloudName = "test_cloud",
            ApiKey = "test_api_key_secret_111",
            ApiSecret = "test_api_secret_999",
            ProfilePicturesFolder = "alumni/profile-pictures"
        });

        var service = new CloudinaryImageStorageService(
            options,
            logger,
            (uploadParams, _, _) =>
            {
                capturedParams = uploadParams;
                return Task.FromResult(new ImageUploadResult
                {
                    StatusCode = HttpStatusCode.OK,
                    PublicId = $"alumni/profile-pictures/{uploadParams.PublicId}",
                    SecureUrl = new Uri($"https://res.cloudinary.com/test_cloud/image/upload/v1/alumni/profile-pictures/{uploadParams.PublicId}.jpg")
                });
            },
            (_, _, _) => Task.FromResult(new DeletionResult { Result = "ok" }));

        var formFile = CreateFormFile(ValidJpegBytes, "my_photo.jpg", "image/jpeg");
        var result = await service.UploadProfileImageAsync(formFile, userId: 42);

        Assert.NotNull(capturedParams);
        Assert.Equal("alumni/profile-pictures", capturedParams!.Folder);
        Assert.StartsWith("user_42_", capturedParams.PublicId);
        Assert.StartsWith("https://res.cloudinary.com/", result.SecureUrl);
        Assert.Contains("user_42_", result.PublicId);

        Assert.All(logger.Messages, msg =>
        {
            Assert.DoesNotContain("test_api_key_secret_111", msg);
            Assert.DoesNotContain("test_api_secret_999", msg);
        });
    }

    [Fact]
    public async Task CloudinaryService_ThrowsClearErrorWhenCredentialsMissing()
    {
        var logger = new RecordingLogger<CloudinaryImageStorageService>();
        var options = Options.Create(new CloudinaryOptions
        {
            CloudName = "my_cloud",
            ApiKey = "",
            ApiSecret = ""
        });

        var service = new CloudinaryImageStorageService(
            options,
            logger,
            (_, _, _) => throw new InvalidOperationException("Should not be invoked"),
            (_, _, _) => Task.FromResult(new DeletionResult { Result = "ok" }));

        var formFile = CreateFormFile(ValidPngBytes, "avatar.png", "image/png");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UploadProfileImageAsync(formFile, userId: 1));

        Assert.Contains(CloudinaryOptions.ApiKeyEnvKey, ex.Message);
        Assert.Contains(CloudinaryOptions.ApiSecretEnvKey, ex.Message);
    }

    [Fact]
    public async Task EditProfile_UploadsReplacesAndDeletesPreviousImage_OnlyForAuthenticatedUser()
    {
        using var db = CreateInMemoryDb();
        var userA = new User { Name = "User A", Email = "a@alumni.edu.tr", Role = "Alumni", PasswordHash = "hash" };
        var userB = new User
        {
            Name = "User B",
            Email = "b@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = "hash",
            ProfileImageUrl = "https://res.cloudinary.com/demo/image/upload/user_b.jpg",
            ProfileImagePublicId = "alumni/profile-pictures/user_b"
        };
        db.Users.AddRange(userA, userB);
        await db.SaveChangesAsync();

        var storage = new FakeImageStorageService();
        var controller = CreateAuthenticatedController(db, storage, userA);

        // 1. Initial upload by User A (even if model attempts to specify User B's Id, ClaimTypes.NameIdentifier wins)
        var firstFile = CreateFormFile(ValidPngBytes, "first.png", "image/png");
        var firstResult = await controller.EditProfile(new EditProfileViewModel
        {
            UserId = userB.Id,
            Name = "User A Updated",
            Email = "a@alumni.edu.tr",
            ProfilePicture = firstFile
        });

        Assert.IsType<RedirectToActionResult>(firstResult);
        var updatedA = await db.Users.FindAsync(userA.Id);
        var unchangedB = await db.Users.FindAsync(userB.Id);

        Assert.Equal("https://res.cloudinary.com/test/image/upload/v1/upload_1.png", updatedA!.ProfileImageUrl);
        Assert.Equal("alumni/profile-pictures/upload_1", updatedA.ProfileImagePublicId);
        Assert.Empty(storage.DeletedPublicIds);

        // User B must be completely untouched
        Assert.Equal("alumni/profile-pictures/user_b", unchangedB!.ProfileImagePublicId);

        // 2. Replace User A's image -> previous Cloudinary image is deleted after DB save
        var secondFile = CreateFormFile(ValidWebpBytes, "second.webp", "image/webp");
        var secondResult = await controller.EditProfile(new EditProfileViewModel
        {
            Name = "User A Updated",
            Email = "a@alumni.edu.tr",
            ProfilePicture = secondFile
        });

        Assert.IsType<RedirectToActionResult>(secondResult);
        var replacedA = await db.Users.FindAsync(userA.Id);
        Assert.Equal("https://res.cloudinary.com/test/image/upload/v1/upload_2.png", replacedA!.ProfileImageUrl);
        Assert.Equal("alumni/profile-pictures/upload_2", replacedA.ProfileImagePublicId);
        Assert.Single(storage.DeletedPublicIds, "alumni/profile-pictures/upload_1");

        // 3. Remove User A's image -> returns to default avatar (null) and deletes image from Cloudinary
        var removeResult = await controller.EditProfile(new EditProfileViewModel
        {
            Name = "User A Updated",
            Email = "a@alumni.edu.tr",
            RemoveProfilePicture = true
        });

        Assert.IsType<RedirectToActionResult>(removeResult);
        var clearedA = await db.Users.FindAsync(userA.Id);
        Assert.Null(clearedA!.ProfileImageUrl);
        Assert.Null(clearedA.ProfileImagePublicId);
        Assert.Contains("alumni/profile-pictures/upload_2", storage.DeletedPublicIds);
    }

    [Fact]
    public async Task EditProfile_WhenUploadFails_PreservesExistingAvatarAndShowsFriendlyError()
    {
        using var db = CreateInMemoryDb();
        var user = new User
        {
            Name = "Grace Hopper",
            Email = "grace@alumni.edu.tr",
            Role = "Alumni",
            PasswordHash = "hash",
            ProfileImageUrl = "https://res.cloudinary.com/test/image/upload/existing.jpg",
            ProfileImagePublicId = "alumni/profile-pictures/existing"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var storage = new FakeImageStorageService
        {
            ExceptionOnUpload = new InvalidOperationException("Cloudinary internal secret_key_xyz failed")
        };
        var controller = CreateAuthenticatedController(db, storage, user);

        var result = await controller.EditProfile(new EditProfileViewModel
        {
            Name = "Grace Hopper",
            Email = "grace@alumni.edu.tr",
            ProfilePicture = CreateFormFile(ValidJpegBytes, "new.jpg", "image/jpeg")
        });

        var viewResult = Assert.IsType<ViewResult>(result);
        Assert.False(controller.ModelState.IsValid);
        var error = controller.ModelState[nameof(EditProfileViewModel.ProfilePicture)]!.Errors.Single().ErrorMessage;
        Assert.DoesNotContain("secret_key_xyz", error);

        var reloaded = await db.Users.FindAsync(user.Id);
        Assert.Equal("alumni/profile-pictures/existing", reloaded!.ProfileImagePublicId);
        Assert.Empty(storage.DeletedPublicIds);
    }

    [Fact]
    public async Task EditProfile_ExistingUserWithoutAvatar_CanEditProfileNormally()
    {
        using var db = CreateInMemoryDb();
        var user = new User
        {
            Name = "No Avatar Member",
            Email = "noavatar@alumni.edu.tr",
            Role = "Student",
            PasswordHash = "hash"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var storage = new FakeImageStorageService();
        var controller = CreateAuthenticatedController(db, storage, user);

        var getView = Assert.IsType<ViewResult>(await controller.EditProfile());
        var getVm = Assert.IsType<EditProfileViewModel>(getView.Model);
        Assert.Null(getVm.CurrentProfileImageUrl);

        var postResult = await controller.EditProfile(new EditProfileViewModel
        {
            Name = "Renamed Member",
            Email = "noavatar@alumni.edu.tr"
        });

        Assert.IsType<RedirectToActionResult>(postResult);
        var updated = await db.Users.FindAsync(user.Id);
        Assert.Equal("Renamed Member", updated!.Name);
        Assert.Null(updated.ProfileImageUrl);
        Assert.Equal(0, storage.UploadCount);
    }

    [Fact]
    public void EditProfile_IsProtectedByAuthorizeAntiForgeryAndBindNeverGuards()
    {
        var editMethods = typeof(AccountController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.Name == nameof(AccountController.EditProfile))
            .ToList();

        Assert.Equal(2, editMethods.Count);
        Assert.All(editMethods, m => Assert.NotNull(m.GetCustomAttribute<AuthorizeAttribute>()));

        var postEdit = editMethods.Single(m => m.GetCustomAttribute<HttpPostAttribute>() is not null);
        Assert.NotNull(postEdit.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());

        Assert.NotNull(typeof(EditProfileViewModel).GetProperty(nameof(EditProfileViewModel.UserId))!.GetCustomAttribute<BindNeverAttribute>());
        Assert.NotNull(typeof(EditProfileViewModel).GetProperty(nameof(EditProfileViewModel.CurrentProfileImageUrl))!.GetCustomAttribute<BindNeverAttribute>());
    }

    private static IFormFile CreateFormFile(byte[] bytes, string fileName, string contentType)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "ProfilePicture", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static AlumniDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<AlumniDbContext>()
            .UseInMemoryDatabase($"AlumniCloudinaryTests_{Guid.NewGuid():N}")
            .Options;
        return new AlumniDbContext(options);
    }

    private static AccountController CreateAuthenticatedController(
        AlumniDbContext db,
        IImageStorageService imageStorageService,
        User authenticatedUser)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Admin:Email"] = "admin@alumni.edu.tr"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IAuthenticationService, FakeAuthenticationService>();
        services.AddSingleton<IUrlHelperFactory, UrlHelperFactory>();
        var serviceProvider = services.BuildServiceProvider();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, authenticatedUser.Id.ToString()),
            new(ClaimTypes.Name, authenticatedUser.Name),
            new(ClaimTypes.Email, authenticatedUser.Email),
            new(ClaimTypes.Role, authenticatedUser.Role)
        };

        var httpContext = new DefaultHttpContext
        {
            RequestServices = serviceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies"))
        };

        return new AccountController(
            db,
            new PasswordHasher<User>(),
            config,
            new NoOpEmailSender(),
            imageStorageService,
            new FakeWebHostEnvironment(),
            new RecordingLogger<AccountController>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext,
                RouteData = new Microsoft.AspNetCore.Routing.RouteData()
            },
            TempData = new TempDataDictionary(httpContext, new InMemoryTempDataProvider())
        };
    }

    private sealed class FakeImageStorageService : IImageStorageService
    {
        public int UploadCount { get; private set; }
        public List<string> DeletedPublicIds { get; } = [];
        public Exception? ExceptionOnUpload { get; set; }

        public Task<ProfileImageUploadResult> UploadProfileImageAsync(
            IFormFile file,
            int userId,
            CancellationToken cancellationToken = default)
        {
            if (ExceptionOnUpload is not null)
            {
                throw ExceptionOnUpload;
            }

            UploadCount++;
            var publicId = $"alumni/profile-pictures/upload_{UploadCount}";
            var url = $"https://res.cloudinary.com/test/image/upload/v1/upload_{UploadCount}.png";
            return Task.FromResult(new ProfileImageUploadResult(publicId, url));
        }

        public Task<bool> DeleteImageAsync(string publicId, CancellationToken cancellationToken = default)
        {
            DeletedPublicIds.Add(publicId);
            return Task.FromResult(true);
        }
    }

    private sealed class NoOpEmailSender : IEmailSender
    {
        public Task SendEmailAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeAuthenticationService : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());
        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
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
