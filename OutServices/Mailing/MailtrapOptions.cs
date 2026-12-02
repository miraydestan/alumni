namespace Alumni.OutServices.Mailing;

/// <summary>
/// Strongly typed configuration for Mailtrap SMTP email delivery.
/// Bound from the "Mailtrap" configuration section (e.g., Mailtrap__* environment variables).
/// </summary>
public sealed class MailtrapOptions
{
    public const string SectionName = "Mailtrap";

    public string Host { get; set; } = "sandbox.smtp.mailtrap.io";

    public int Port { get; set; } = 2525;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string FromEmail { get; set; } = string.Empty;

    public string FromName { get; set; } = "Alumni Tracking System";

    public int TimeoutMilliseconds { get; set; } = 15_000;
}
