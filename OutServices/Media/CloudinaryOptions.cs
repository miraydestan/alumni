namespace Alumni.OutServices.Media;

/// <summary>
/// Strongly typed configuration for Cloudinary cloud image storage.
/// Populated from the "Cloudinary" configuration section and CLOUDINARY_* environment variables.
/// </summary>
public sealed class CloudinaryOptions
{
    public const string SectionName = "Cloudinary";

    public const string CloudNameEnvKey = "CLOUDINARY_CLOUD_NAME";
    public const string ApiKeyEnvKey = "CLOUDINARY_API_KEY";
    public const string ApiSecretEnvKey = "CLOUDINARY_API_SECRET";

    public const long DefaultMaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB

    public string CloudName { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public string ApiSecret { get; set; } = string.Empty;

    public string ProfilePicturesFolder { get; set; } = "alumni/profile-pictures";

    public long MaxFileSizeBytes { get; set; } = DefaultMaxFileSizeBytes;
}
