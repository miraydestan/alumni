using System.Net;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.Extensions.Options;

namespace Alumni.OutServices.Media;

/// <summary>
/// Cloudinary-backed implementation of <see cref="IImageStorageService"/> for user profile pictures.
/// </summary>
public sealed class CloudinaryImageStorageService : IImageStorageService
{
    private static readonly string[] AllowedCloudinaryFormats = ["jpg", "jpeg", "png", "webp"];

    private readonly IOptions<CloudinaryOptions> _options;
    private readonly ILogger<CloudinaryImageStorageService> _logger;
    private readonly Func<ImageUploadParams, CloudinaryOptions, CancellationToken, Task<ImageUploadResult>> _uploadExecutor;
    private readonly Func<DeletionParams, CloudinaryOptions, CancellationToken, Task<DeletionResult>> _deleteExecutor;

    public CloudinaryImageStorageService(
        IOptions<CloudinaryOptions> options,
        ILogger<CloudinaryImageStorageService> logger)
        : this(options, logger, ExecuteCloudinaryUploadAsync, ExecuteCloudinaryDeleteAsync)
    {
    }

    internal CloudinaryImageStorageService(
        IOptions<CloudinaryOptions> options,
        ILogger<CloudinaryImageStorageService> logger,
        Func<ImageUploadParams, CloudinaryOptions, CancellationToken, Task<ImageUploadResult>> uploadExecutor,
        Func<DeletionParams, CloudinaryOptions, CancellationToken, Task<DeletionResult>> deleteExecutor)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _uploadExecutor = uploadExecutor ?? throw new ArgumentNullException(nameof(uploadExecutor));
        _deleteExecutor = deleteExecutor ?? throw new ArgumentNullException(nameof(deleteExecutor));
    }

    public async Task<ProfileImageUploadResult> UploadProfileImageAsync(
        IFormFile file,
        int userId,
        CancellationToken cancellationToken = default)
    {
        if (userId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(userId), "A valid user identifier is required.");
        }

        var settings = _options.Value ?? new CloudinaryOptions();

        // Validate file size, extension, and actual image magic bytes before touching Cloudinary
        var validated = await ProfileImageValidation.ValidateAsync(
            file,
            settings.MaxFileSizeBytes,
            cancellationToken);

        ValidateCredentials(settings);

        var folder = string.IsNullOrWhiteSpace(settings.ProfilePicturesFolder)
            ? "alumni/profile-pictures"
            : settings.ProfilePicturesFolder.Trim().Trim('/');

        var publicIdSuffix = $"user_{userId}_{Guid.NewGuid():N}";

        await using var stream = new MemoryStream(validated.Content, writable: false);
        var uploadParams = new ImageUploadParams
        {
            File = new FileDescription(validated.SafeFileName, stream),
            Folder = folder,
            PublicId = publicIdSuffix,
            UniqueFilename = false,
            Overwrite = false,
            AllowedFormats = AllowedCloudinaryFormats,
            Transformation = new Transformation()
                .Width(400)
                .Height(400)
                .Crop("fill")
                .Gravity("face")
                .Quality("auto")
                .FetchFormat("auto")
        };

        ImageUploadResult result;
        try
        {
            result = await _uploadExecutor(uploadParams, settings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Cloudinary profile image upload failed for user {UserId} ({ErrorType}).",
                userId,
                ex.GetType().Name);
            throw new InvalidOperationException("Failed to upload profile image to cloud storage.", ex);
        }

        if (result is null || result.Error is not null || result.StatusCode != HttpStatusCode.OK
            || string.IsNullOrWhiteSpace(result.PublicId) || result.SecureUrl is null)
        {
            var statusCode = result?.StatusCode;
            _logger.LogError(
                "Cloudinary returned an unsuccessful upload response for user {UserId} (StatusCode: {StatusCode}).",
                userId,
                statusCode);
            throw new InvalidOperationException("Cloud image storage rejected the profile picture upload.");
        }

        _logger.LogInformation(
            "Profile image uploaded to Cloudinary for user {UserId} (Format: {Format}).",
            userId,
            validated.DetectedFormat);

        return new ProfileImageUploadResult(result.PublicId, result.SecureUrl.ToString());
    }

    public async Task<bool> DeleteImageAsync(
        string publicId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicId))
        {
            return false;
        }

        var settings = _options.Value ?? new CloudinaryOptions();
        ValidateCredentials(settings);

        var deletionParams = new DeletionParams(publicId.Trim())
        {
            ResourceType = ResourceType.Image,
            Invalidate = true
        };

        try
        {
            var result = await _deleteExecutor(deletionParams, settings, cancellationToken);
            if (result is null || result.Error is not null)
            {
                _logger.LogWarning(
                    "Cloudinary image deletion returned an error status (StatusCode: {StatusCode}).",
                    result?.StatusCode);
                return false;
            }

            var deleted = string.Equals(result.Result, "ok", StringComparison.OrdinalIgnoreCase)
                || string.Equals(result.Result, "not found", StringComparison.OrdinalIgnoreCase);

            if (deleted)
            {
                _logger.LogInformation("Previous Cloudinary profile image cleanup completed (Result: {Result}).", result.Result);
            }

            return deleted;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Cloudinary image deletion failed ({ErrorType}).",
                ex.GetType().Name);
            return false;
        }
    }

    private void ValidateCredentials(CloudinaryOptions settings)
    {
        var missingKeys = new List<string>();

        if (string.IsNullOrWhiteSpace(settings.CloudName))
        {
            missingKeys.Add(CloudinaryOptions.CloudNameEnvKey);
        }

        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            missingKeys.Add(CloudinaryOptions.ApiKeyEnvKey);
        }

        if (string.IsNullOrWhiteSpace(settings.ApiSecret))
        {
            missingKeys.Add(CloudinaryOptions.ApiSecretEnvKey);
        }

        if (missingKeys.Count > 0)
        {
            var keysText = string.Join(", ", missingKeys);
            _logger.LogError(
                "Cloudinary operation aborted due to missing configuration keys: {MissingKeys}.",
                keysText);

            throw new InvalidOperationException(
                $"Cloudinary configuration is incomplete. Check the following environment variables: {keysText}.");
        }
    }

    private static Cloudinary CreateClient(CloudinaryOptions settings)
    {
        var account = new Account(
            settings.CloudName.Trim(),
            settings.ApiKey.Trim(),
            settings.ApiSecret.Trim());

        var cloudinary = new Cloudinary(account);
        cloudinary.Api.Secure = true;
        return cloudinary;
    }

    private static Task<ImageUploadResult> ExecuteCloudinaryUploadAsync(
        ImageUploadParams uploadParams,
        CloudinaryOptions settings,
        CancellationToken cancellationToken)
    {
        var cloudinary = CreateClient(settings);
        return cloudinary.UploadAsync(uploadParams, cancellationToken);
    }

    private static Task<DeletionResult> ExecuteCloudinaryDeleteAsync(
        DeletionParams deletionParams,
        CloudinaryOptions settings,
        CancellationToken cancellationToken)
    {
        var cloudinary = CreateClient(settings);
        return cloudinary.DestroyAsync(deletionParams);
    }
}
