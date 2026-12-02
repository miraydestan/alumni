using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Alumni.OutServices.Mailing;

/// <summary>
/// MailKit-based SMTP email sender configured for Mailtrap (STARTTLS + SMTP authentication).
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private const int DefaultTimeoutMilliseconds = 15_000;

    private readonly IOptions<MailtrapOptions> _options;
    private readonly ILogger<SmtpEmailSender> _logger;
    private readonly Func<ISmtpClient> _smtpClientFactory;

    public SmtpEmailSender(
        IOptions<MailtrapOptions> options,
        ILogger<SmtpEmailSender> logger)
        : this(options, logger, static () => new SmtpClient())
    {
    }

    internal SmtpEmailSender(
        IOptions<MailtrapOptions> options,
        ILogger<SmtpEmailSender> logger,
        Func<ISmtpClient> smtpClientFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _smtpClientFactory = smtpClientFactory ?? throw new ArgumentNullException(nameof(smtpClientFactory));
    }

    public async Task SendEmailAsync(
        string toEmail,
        string subject,
        string htmlBody,
        CancellationToken cancellationToken = default)
    {
        var recipient = ParseRequiredMailboxAddress(toEmail, nameof(toEmail));

        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException("Email subject is required.", nameof(subject));
        }

        if (string.IsNullOrWhiteSpace(htmlBody))
        {
            throw new ArgumentException("Email HTML body is required.", nameof(htmlBody));
        }

        var settings = _options.Value ?? new MailtrapOptions();
        var sender = ValidateConfiguration(settings);

        var message = BuildMessage(sender, recipient, subject.Trim(), htmlBody);

        using var client = _smtpClientFactory();
        client.Timeout = settings.TimeoutMilliseconds > 0
            ? settings.TimeoutMilliseconds
            : DefaultTimeoutMilliseconds;

        var host = settings.Host.Trim();
        var port = settings.Port;

        try
        {
            await client.ConnectAsync(host, port, SecureSocketOptions.StartTls, cancellationToken);
            await client.AuthenticateAsync(settings.Username.Trim(), settings.Password, cancellationToken);
            await client.SendAsync(new SendRequest(message), cancellationToken);

            _logger.LogInformation(
                "Email successfully handed off to SMTP server {Host}:{Port}.",
                host,
                port);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AuthenticationException ex)
        {
            _logger.LogError(
                "SMTP authentication failed for {Host}:{Port}. Verify Mailtrap__Username and Mailtrap__Password configuration.",
                host,
                port);

            throw new InvalidOperationException(
                $"SMTP authentication failed while connecting to {host}:{port}. Check Mailtrap credentials.",
                ex);
        }
        catch (SmtpCommandException ex)
        {
            _logger.LogError(
                "SMTP command failed on {Host}:{Port} with status code {StatusCode}.",
                host,
                port,
                ex.StatusCode);

            throw new InvalidOperationException(
                $"SMTP server {host}:{port} rejected the command with status {ex.StatusCode}.",
                ex);
        }
        catch (SmtpProtocolException ex)
        {
            _logger.LogError(
                "SMTP protocol error occurred while communicating with {Host}:{Port}.",
                host,
                port);

            throw new InvalidOperationException(
                $"SMTP protocol error occurred while communicating with {host}:{port}.",
                ex);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            _logger.LogError(
                "Network or connection error ({ErrorType}) occurred while connecting to SMTP server {Host}:{Port}.",
                ex.GetType().Name,
                host,
                port);

            throw new InvalidOperationException(
                $"Failed to connect to SMTP server {host}:{port}.",
                ex);
        }
        finally
        {
            if (client.IsConnected)
            {
                try
                {
                    await client.DisconnectAsync(true, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        "Failed to cleanly disconnect from SMTP server {Host}:{Port} ({ErrorType}).",
                        host,
                        port,
                        ex.GetType().Name);
                }
            }
        }
    }

    private MailboxAddress ValidateConfiguration(MailtrapOptions settings)
    {
        var invalidKeys = new List<string>();

        if (string.IsNullOrWhiteSpace(settings.Host))
        {
            invalidKeys.Add($"{MailtrapOptions.SectionName}:Host");
        }

        if (settings.Port is < 1 or > 65535)
        {
            invalidKeys.Add($"{MailtrapOptions.SectionName}:Port");
        }

        if (string.IsNullOrWhiteSpace(settings.Username))
        {
            invalidKeys.Add($"{MailtrapOptions.SectionName}:Username");
        }

        if (string.IsNullOrWhiteSpace(settings.Password))
        {
            invalidKeys.Add($"{MailtrapOptions.SectionName}:Password");
        }

        MailboxAddress? fromAddress = null;
        if (string.IsNullOrWhiteSpace(settings.FromEmail)
            || !TryParseSingleMailboxAddress(settings.FromEmail.Trim(), out fromAddress))
        {
            invalidKeys.Add($"{MailtrapOptions.SectionName}:FromEmail");
        }

        if (invalidKeys.Count > 0)
        {
            var keysText = string.Join(", ", invalidKeys);
            _logger.LogError(
                "Email sending aborted due to missing or invalid SMTP configuration keys: {MissingKeys}.",
                keysText);

            throw new InvalidOperationException(
                $"Mailtrap SMTP configuration is incomplete or invalid. Check the following configuration keys: {keysText}.");
        }

        var fromName = string.IsNullOrWhiteSpace(settings.FromName)
            ? string.Empty
            : settings.FromName.Trim();

        return new MailboxAddress(fromName, fromAddress!.Address);
    }

    private static MailboxAddress ParseRequiredMailboxAddress(string address, string paramName)
    {
        if (string.IsNullOrWhiteSpace(address) || !TryParseSingleMailboxAddress(address.Trim(), out var parsed))
        {
            throw new ArgumentException("A valid email address is required.", paramName);
        }

        return parsed!;
    }

    private static bool TryParseSingleMailboxAddress(string input, out MailboxAddress? address)
    {
        address = null;
        if (!MailboxAddress.TryParse(input, out var parsed))
        {
            return false;
        }

        // Guard against bare local-part strings without a domain
        var atIndex = parsed.Address.IndexOf('@');
        if (atIndex <= 0 || atIndex >= parsed.Address.Length - 1)
        {
            return false;
        }

        address = parsed;
        return true;
    }

    private static MimeMessage BuildMessage(
        MailboxAddress sender,
        MailboxAddress recipient,
        string subject,
        string htmlBody)
    {
        var message = new MimeMessage();
        message.From.Add(sender);
        message.To.Add(recipient);
        message.Subject = subject;

        var bodyBuilder = new BodyBuilder
        {
            HtmlBody = htmlBody
        };
        message.Body = bodyBuilder.ToMessageBody();

        return message;
    }
}
