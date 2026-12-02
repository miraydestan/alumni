using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;

namespace Alumni.Models;

public static class UserTokenPurposes
{
    public const string EmailVerification = "EmailVerification";
    public const string PasswordReset = "PasswordReset";
}

/// <summary>
/// Persists hashed, single-use, time-limited security tokens for email verification and password resets.
/// Raw tokens are never stored in the database.
/// </summary>
public class UserToken
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? UsedAtUtc { get; set; }

    [JsonIgnore]
    public User? User { get; set; }

    public bool IsActiveAt(DateTime utcNow) =>
        UsedAtUtc is null && ExpiresAtUtc > utcNow;

    /// <summary>
    /// Generates a cryptographically random 256-bit URL-safe token.
    /// </summary>
    public static string GenerateRawToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    /// <summary>
    /// Computes the lowercase SHA-256 hex digest of a raw token for secure database storage and lookup.
    /// </summary>
    public static string ComputeTokenHash(string rawToken)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }
}
