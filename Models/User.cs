using System.Text.Json.Serialization;

namespace Alumni.Models;

public class User
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;

    [JsonIgnore]
    public string PasswordHash { get; set; } = string.Empty;

    public string Role { get; set; } = "Alumni";

    public bool IsEmailVerified { get; set; } = true;

    public string? ProfileImageUrl { get; set; }

    [JsonIgnore]
    public string? ProfileImagePublicId { get; set; }

    [JsonIgnore]
    public ICollection<JobPosting> JobPostings { get; set; } = new List<JobPosting>();

    [JsonIgnore]
    public ICollection<Application> Applications { get; set; } = new List<Application>();

    [JsonIgnore]
    public ICollection<UserToken> Tokens { get; set; } = new List<UserToken>();
}
