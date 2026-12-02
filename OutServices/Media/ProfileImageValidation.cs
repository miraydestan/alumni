namespace Alumni.OutServices.Media;

/// <summary>
/// Validated profile image metadata with a server-generated safe filename.
/// </summary>
public sealed record ValidatedProfileImage(string DetectedFormat, string SafeFileName, byte[] Content);

/// <summary>
/// Validates uploaded profile images by size, extension allowlist, and actual binary magic bytes.
/// Does not trust client-provided filenames or MIME Content-Type headers.
/// </summary>
public static class ProfileImageValidation
{
    private static readonly Dictionary<string, string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "jpeg",
        [".jpeg"] = "jpeg",
        [".png"] = "png",
        [".webp"] = "webp"
    };

    public static async Task<ValidatedProfileImage> ValidateAsync(
        IFormFile? file,
        long maxFileSizeBytes,
        CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length <= 0)
        {
            throw new ArgumentException("Please select a non-empty image file to upload.", nameof(file));
        }

        var effectiveLimit = maxFileSizeBytes > 0
            ? maxFileSizeBytes
            : CloudinaryOptions.DefaultMaxFileSizeBytes;

        if (file.Length > effectiveLimit)
        {
            var maxMb = Math.Round(effectiveLimit / (1024d * 1024d), 1);
            throw new ArgumentException($"Profile picture must not exceed {maxMb:0.#} MB.", nameof(file));
        }

        var rawExtension = Path.GetExtension(file.FileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(rawExtension) || !AllowedExtensions.TryGetValue(rawExtension, out var expectedFormat))
        {
            throw new ArgumentException("Only JPEG, PNG, and WebP images are supported.", nameof(file));
        }

        await using var sourceStream = file.OpenReadStream();
        using var buffer = new MemoryStream((int)Math.Min(file.Length, effectiveLimit));

        // Read bounded bytes so even a spoofed Content-Length cannot exceed the limit in memory
        var chunk = new byte[16 * 1024];
        long totalRead = 0;
        int bytesRead;
        while ((bytesRead = await sourceStream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken)) > 0)
        {
            totalRead += bytesRead;
            if (totalRead > effectiveLimit)
            {
                var maxMb = Math.Round(effectiveLimit / (1024d * 1024d), 1);
                throw new ArgumentException($"Profile picture must not exceed {maxMb:0.#} MB.", nameof(file));
            }

            buffer.Write(chunk, 0, bytesRead);
        }

        if (totalRead < 12)
        {
            throw new ArgumentException("The uploaded file is not a valid JPEG, PNG, or WebP image.", nameof(file));
        }

        var content = buffer.ToArray();
        var detectedFormat = DetectImageFormat(content);
        if (detectedFormat is null || !string.Equals(detectedFormat, expectedFormat, StringComparison.Ordinal))
        {
            throw new ArgumentException("The uploaded file content does not match a valid JPEG, PNG, or WebP image.", nameof(file));
        }

        var canonicalExtension = detectedFormat switch
        {
            "jpeg" => "jpg",
            "png" => "png",
            "webp" => "webp",
            _ => throw new ArgumentException("Only JPEG, PNG, and WebP images are supported.", nameof(file))
        };

        // Always generate a server-side safe filename; never forward client filenames
        var safeFileName = $"avatar_{Guid.NewGuid():N}.{canonicalExtension}";
        return new ValidatedProfileImage(detectedFormat, safeFileName, content);
    }

    /// <summary>
    /// Inspects file header magic bytes to determine whether the payload is JPEG, PNG, or WebP.
    /// </summary>
    public static string? DetectImageFormat(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12)
        {
            return null;
        }

        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "jpeg";
        }

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return "png";
        }

        // WebP: "RIFF" .... "WEBP"
        if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46
            && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return "webp";
        }

        return null;
    }
}
