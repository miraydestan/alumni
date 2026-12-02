namespace Alumni.OutServices.Mailing;

/// <summary>
/// Outbound mailing abstraction for asynchronous HTML email delivery.
/// </summary>
public interface IEmailSender
{
    /// <summary>
    /// Sends an HTML email asynchronously to the specified recipient.
    /// </summary>
    /// <param name="toEmail">Recipient email address.</param>
    /// <param name="subject">Email subject line.</param>
    /// <param name="htmlBody">HTML content of the email body.</param>
    /// <param name="cancellationToken">Token to observe for cancellation.</param>
    Task SendEmailAsync(
        string toEmail,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default);
}
