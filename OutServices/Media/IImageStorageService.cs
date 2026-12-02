namespace Alumni.OutServices.Media;

/// <summary>
/// Represents the result of a successful cloud profile image upload.
/// </summary>
public sealed record ProfileImageUploadResult(string PublicId, string SecureUrl);

/// <summary>
/// Outbound media storage abstraction for uploading and deleting user profile images.
/// </summary>
public interface IImageStorageService
{
    Task<ProfileImageUploadResult> UploadProfileImageAsync(
        IFormFile file,
        int userId,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteImageAsync(
        string publicId,
        CancellationToken cancellationToken = default);
}
