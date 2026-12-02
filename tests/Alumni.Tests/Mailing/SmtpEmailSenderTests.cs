using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Alumni.OutServices.Mailing;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using Xunit;
using AuthenticationException = MailKit.Security.AuthenticationException;

namespace Alumni.Tests.Mailing;

public sealed class SmtpEmailSenderTests
{
    [Fact]
    public void MailtrapOptions_DefaultsMatchMailtrapSandbox()
    {
        var options = new MailtrapOptions();

        Assert.Equal("Mailtrap", MailtrapOptions.SectionName);
        Assert.Equal("sandbox.smtp.mailtrap.io", options.Host);
        Assert.Equal(2525, options.Port);
        Assert.Equal(string.Empty, options.Username);
        Assert.Equal(string.Empty, options.Password);
        Assert.Equal(string.Empty, options.FromEmail);
        Assert.Equal("Alumni Tracking System", options.FromName);
    }

    [Fact]
    public void ConfigurationBinding_BindsMailtrapSectionAndEnvironmentOverrides()
    {
        var envPrefix = $"TEST_MAILTRAP_{Guid.NewGuid():N}_";
        var keys = new Dictionary<string, string?>
        {
            [$"{envPrefix}Mailtrap__Host"] = "sandbox.smtp.mailtrap.io",
            [$"{envPrefix}Mailtrap__Port"] = "2525",
            [$"{envPrefix}Mailtrap__Username"] = "env_user_123",
            [$"{envPrefix}Mailtrap__Password"] = "env_pass_secret_456",
            [$"{envPrefix}Mailtrap__FromEmail"] = "noreply@alumni.edu.tr",
            [$"{envPrefix}Mailtrap__FromName"] = "Alumni Portal"
        };

        try
        {
            foreach (var kvp in keys)
            {
                Environment.SetEnvironmentVariable(kvp.Key, kvp.Value);
            }

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Mailtrap:Host"] = "fallback.example.com",
                    ["Mailtrap:Port"] = "587",
                    ["Mailtrap:FromName"] = "Fallback Name"
                })
                .AddEnvironmentVariables(envPrefix)
                .Build();

            var services = new ServiceCollection();
            services.AddLogging();
            services.Configure<MailtrapOptions>(configuration.GetSection(MailtrapOptions.SectionName));
            services.AddScoped<IEmailSender, SmtpEmailSender>();

            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();

            var bound = scope.ServiceProvider.GetRequiredService<IOptions<MailtrapOptions>>().Value;
            var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

            Assert.IsType<SmtpEmailSender>(sender);
            Assert.Equal("sandbox.smtp.mailtrap.io", bound.Host);
            Assert.Equal(2525, bound.Port);
            Assert.Equal("env_user_123", bound.Username);
            Assert.Equal("env_pass_secret_456", bound.Password);
            Assert.Equal("noreply@alumni.edu.tr", bound.FromEmail);
            Assert.Equal("Alumni Portal", bound.FromName);
        }
        finally
        {
            foreach (var key in keys.Keys)
            {
                Environment.SetEnvironmentVariable(key, null);
            }
        }
    }

    [Fact]
    public void ServiceRegistration_SucceedsWhenCredentialsAreMissing()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Mailtrap:Host"] = "sandbox.smtp.mailtrap.io",
                ["Mailtrap:Port"] = "2525",
                ["Mailtrap:FromName"] = "Alumni Tracking System"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<MailtrapOptions>(configuration.GetSection(MailtrapOptions.SectionName));
        services.AddScoped<IEmailSender, SmtpEmailSender>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        Assert.IsType<SmtpEmailSender>(sender);
    }

    [Theory]
    [InlineData("", 2525, "user", "pass", "from@alumni.edu.tr", "Mailtrap:Host")]
    [InlineData("sandbox.smtp.mailtrap.io", 0, "user", "pass", "from@alumni.edu.tr", "Mailtrap:Port")]
    [InlineData("sandbox.smtp.mailtrap.io", 70000, "user", "pass", "from@alumni.edu.tr", "Mailtrap:Port")]
    [InlineData("sandbox.smtp.mailtrap.io", 2525, "", "pass", "from@alumni.edu.tr", "Mailtrap:Username")]
    [InlineData("sandbox.smtp.mailtrap.io", 2525, "user", "", "from@alumni.edu.tr", "Mailtrap:Password")]
    [InlineData("sandbox.smtp.mailtrap.io", 2525, "user", "pass", "", "Mailtrap:FromEmail")]
    [InlineData("sandbox.smtp.mailtrap.io", 2525, "user", "pass", "not-an-email", "Mailtrap:FromEmail")]
    public async Task SendEmailAsync_ThrowsClearErrorWithoutConnectingOrLoggingSecrets_WhenConfigInvalid(
        string host,
        int port,
        string username,
        string password,
        string fromEmail,
        string expectedMissingKey)
    {
        var clientCreated = false;
        var logger = new RecordingLogger<SmtpEmailSender>();
        var options = Options.Create(new MailtrapOptions
        {
            Host = host,
            Port = port,
            Username = username,
            Password = password,
            FromEmail = fromEmail,
            FromName = "Alumni Tracking System"
        });

        var sender = new SmtpEmailSender(options, logger, () =>
        {
            clientCreated = true;
            return new FakeSmtpClient();
        });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendEmailAsync("recipient@example.com", "Test Subject", "<p>Secret body</p>"));

        Assert.False(clientCreated);
        Assert.Contains(expectedMissingKey, ex.Message);

        if (!string.IsNullOrEmpty(password))
        {
            Assert.DoesNotContain(password, ex.Message);
            Assert.All(logger.Messages, msg => Assert.DoesNotContain(password, msg));
        }

        Assert.All(logger.Messages, msg => Assert.DoesNotContain("Secret body", msg));
    }

    [Theory]
    [InlineData("", "Subject", "<p>Body</p>")]
    [InlineData("invalid-recipient", "Subject", "<p>Body</p>")]
    [InlineData("recipient@example.com", "", "<p>Body</p>")]
    [InlineData("recipient@example.com", "Subject", "   ")]
    public async Task SendEmailAsync_ValidatesArgumentsBeforeConnecting(
        string toEmail,
        string subject,
        string htmlBody)
    {
        var clientCreated = false;
        var logger = new RecordingLogger<SmtpEmailSender>();
        var sender = new SmtpEmailSender(CreateValidOptions(), logger, () =>
        {
            clientCreated = true;
            return new FakeSmtpClient();
        });

        await Assert.ThrowsAsync<ArgumentException>(() =>
            sender.SendEmailAsync(toEmail, subject, htmlBody));

        Assert.False(clientCreated);
    }

    [Fact]
    public async Task SendEmailAsync_ConstructsHtmlMimeMessage_UsesStartTlsAndAuth_DisposesAndHidesSecrets()
    {
        var fakeClient = new FakeSmtpClient();
        var logger = new RecordingLogger<SmtpEmailSender>();
        var options = CreateValidOptions();
        var sender = new SmtpEmailSender(options, logger, () => fakeClient);

        const string sensitiveBody = "<p>Confidential token: TOP_SECRET_BODY_999</p>";
        await sender.SendEmailAsync("graduate@example.com", "Welcome Notice", sensitiveBody);

        Assert.Equal("sandbox.smtp.mailtrap.io", fakeClient.ConnectedHost);
        Assert.Equal(2525, fakeClient.ConnectedPort);
        Assert.Equal(SecureSocketOptions.StartTls, fakeClient.ConnectedSecurity);
        Assert.Equal("test_mailtrap_user", fakeClient.AuthenticatedUser);
        Assert.Equal("test_mailtrap_password_secret", fakeClient.AuthenticatedPassword);
        Assert.True(fakeClient.DisconnectedWithQuit);
        Assert.True(fakeClient.IsDisposed);

        Assert.NotNull(fakeClient.SentMessage);
        var from = Assert.Single(fakeClient.SentMessage!.From.Mailboxes);
        Assert.Equal("Alumni Tracking System", from.Name);
        Assert.Equal("noreply@alumni.edu.tr", from.Address);

        var to = Assert.Single(fakeClient.SentMessage.To.Mailboxes);
        Assert.Equal("graduate@example.com", to.Address);

        Assert.Equal("Welcome Notice", fakeClient.SentMessage.Subject);
        Assert.Equal(sensitiveBody, fakeClient.SentMessage.HtmlBody);

        Assert.NotEmpty(logger.Messages);
        Assert.All(logger.Messages, msg =>
        {
            Assert.DoesNotContain("test_mailtrap_user", msg);
            Assert.DoesNotContain("test_mailtrap_password_secret", msg);
            Assert.DoesNotContain("TOP_SECRET_BODY_999", msg);
            Assert.DoesNotContain("Welcome Notice", msg);
        });
    }

    [Fact]
    public async Task SendEmailAsync_HandlesAuthenticationFailure_DisposesClient_AndDoesNotLogCredentials()
    {
        var fakeClient = new FakeSmtpClient
        {
            ExceptionOnAuthenticate = new AuthenticationException("535 Invalid credentials")
        };
        var logger = new RecordingLogger<SmtpEmailSender>();
        var sender = new SmtpEmailSender(CreateValidOptions(), logger, () => fakeClient);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendEmailAsync("graduate@example.com", "Subject", "<p>Body</p>"));

        Assert.IsType<AuthenticationException>(ex.InnerException);
        Assert.True(fakeClient.DisconnectedWithQuit);
        Assert.True(fakeClient.IsDisposed);

        Assert.All(logger.Messages, msg =>
        {
            Assert.DoesNotContain("test_mailtrap_user", msg);
            Assert.DoesNotContain("test_mailtrap_password_secret", msg);
        });
    }

    [Fact]
    public async Task SendEmailAsync_EndToEndWithRealMailKitSmtpClient_OverLocalStartTlsMockServer()
    {
        using var serverCert = CreateEphemeralServerCertificate();
        await using var mockServer = new LocalStartTlsSmtpServer(serverCert);
        var port = mockServer.Start();

        var logger = new RecordingLogger<SmtpEmailSender>();
        var options = Options.Create(new MailtrapOptions
        {
            Host = "127.0.0.1",
            Port = port,
            Username = "mock_user_abc",
            Password = "mock_password_xyz",
            FromEmail = "noreply@alumni.edu.tr",
            FromName = "Alumni Tracking System",
            TimeoutMilliseconds = 10_000
        });

        var expectedThumbprint = serverCert.Thumbprint;
        var sender = new SmtpEmailSender(options, logger, () =>
        {
            var client = new SmtpClient
            {
                // Test-only certificate pin for the ephemeral local mock server certificate
                ServerCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is X509Certificate2 cert2
                    && string.Equals(cert2.Thumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase)
            };
            return client;
        });

        const string htmlBody = "<h1>Alumni Notification</h1><p>Sent via STARTTLS mock SMTP.</p>";
        await sender.SendEmailAsync("student@example.com", "Mock SMTP Test", htmlBody);

        var captured = await mockServer.WaitForCapturedSessionAsync(TimeSpan.FromSeconds(5));

        Assert.True(captured.StartTlsNegotiated);
        Assert.True(captured.Authenticated);
        Assert.Equal("mock_user_abc", captured.AuthenticatedUsername);
        Assert.Equal("mock_password_xyz", captured.AuthenticatedPassword);
        Assert.Contains("noreply@alumni.edu.tr", captured.MailFrom);
        Assert.Contains("student@example.com", captured.RcptTo);
        Assert.Contains("Subject: Mock SMTP Test", captured.RawMessageData);
        Assert.Contains("Content-Type: text/html", captured.RawMessageData);
        Assert.Contains("Sent via STARTTLS mock SMTP.", captured.RawMessageData);

        Assert.All(logger.Messages, msg =>
        {
            Assert.DoesNotContain("mock_user_abc", msg);
            Assert.DoesNotContain("mock_password_xyz", msg);
            Assert.DoesNotContain("Sent via STARTTLS mock SMTP.", msg);
        });
    }

    private static IOptions<MailtrapOptions> CreateValidOptions() =>
        Options.Create(new MailtrapOptions
        {
            Host = "sandbox.smtp.mailtrap.io",
            Port = 2525,
            Username = "test_mailtrap_user",
            Password = "test_mailtrap_password_secret",
            FromEmail = "noreply@alumni.edu.tr",
            FromName = "Alumni Tracking System"
        });

    private static X509Certificate2 CreateEphemeralServerCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=127.0.0.1",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddIpAddress(IPAddress.Loopback);
        sanBuilder.AddDnsName("localhost");
        request.CertificateExtensions.Add(sanBuilder.Build());

        var notBefore = DateTimeOffset.UtcNow.AddMinutes(-5);
        var notAfter = DateTimeOffset.UtcNow.AddHours(1);
        using var ephemeral = request.CreateSelfSigned(notBefore, notAfter);

        // Export and re-import so SslStream on Windows has an accessible private key
        var pfxBytes = ephemeral.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(pfxBytes, password: null);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class FakeSmtpClient : SmtpClient
    {
        private bool _connected;

        public string? ConnectedHost { get; private set; }
        public int ConnectedPort { get; private set; }
        public SecureSocketOptions ConnectedSecurity { get; private set; }
        public string? AuthenticatedUser { get; private set; }
        public string? AuthenticatedPassword { get; private set; }
        public MimeMessage? SentMessage { get; private set; }
        public bool DisconnectedWithQuit { get; private set; }
        public bool IsDisposed { get; private set; }
        public Exception? ExceptionOnAuthenticate { get; set; }

        public override bool IsConnected => _connected;

        public override Task ConnectAsync(
            string host,
            int port = 0,
            SecureSocketOptions options = SecureSocketOptions.Auto,
            CancellationToken cancellationToken = default)
        {
            ConnectedHost = host;
            ConnectedPort = port;
            ConnectedSecurity = options;
            _connected = true;
            return Task.CompletedTask;
        }

        public override Task AuthenticateAsync(
            Encoding encoding,
            ICredentials credentials,
            CancellationToken cancellationToken = default)
        {
            if (ExceptionOnAuthenticate is not null)
            {
                throw ExceptionOnAuthenticate;
            }

            var networkCred = credentials.GetCredential(new Uri($"smtp://{ConnectedHost}:{ConnectedPort}"), "PLAIN");
            AuthenticatedUser = networkCred?.UserName;
            AuthenticatedPassword = networkCred?.Password;
            return Task.CompletedTask;
        }

        public override Task<SendResult> SendAsync(
            FormatOptions options,
            ISendRequest request,
            CancellationToken cancellationToken = default)
        {
            SentMessage = request.Message;
            return Task.FromResult(new SendResult("250 OK", request.Message.To.Mailboxes.ToList(), Array.Empty<MailboxAddress>()));
        }

        public override Task DisconnectAsync(bool quit, CancellationToken cancellationToken = default)
        {
            DisconnectedWithQuit = quit;
            _connected = false;
            return Task.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class CapturedSmtpSession
    {
        public bool StartTlsNegotiated { get; set; }
        public bool Authenticated { get; set; }
        public string AuthenticatedUsername { get; set; } = string.Empty;
        public string AuthenticatedPassword { get; set; } = string.Empty;
        public string MailFrom { get; set; } = string.Empty;
        public string RcptTo { get; set; } = string.Empty;
        public string RawMessageData { get; set; } = string.Empty;
    }

    private sealed class LocalStartTlsSmtpServer : IAsyncDisposable
    {
        private readonly X509Certificate2 _certificate;
        private readonly TcpListener _listener;
        private readonly TaskCompletionSource<CapturedSmtpSession> _sessionTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _acceptTask;

        public LocalStartTlsSmtpServer(X509Certificate2 certificate)
        {
            _certificate = certificate;
            _listener = new TcpListener(IPAddress.Loopback, 0);
        }

        public int Start()
        {
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptTask = Task.Run(HandleSingleClientAsync);
            return port;
        }

        public async Task<CapturedSmtpSession> WaitForCapturedSessionAsync(TimeSpan timeout)
        {
            var completed = await Task.WhenAny(_sessionTcs.Task, Task.Delay(timeout));
            if (completed != _sessionTcs.Task)
            {
                throw new TimeoutException("Timed out waiting for mock SMTP server session.");
            }

            return await _sessionTcs.Task;
        }

        private async Task HandleSingleClientAsync()
        {
            var captured = new CapturedSmtpSession();
            try
            {
                using var tcpClient = await _listener.AcceptTcpClientAsync();
                Stream stream = tcpClient.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

                await writer.WriteLineAsync("220 localhost Mock Mailtrap SMTP ready");

                while (true)
                {
                    var line = await reader.ReadLineAsync();
                    if (line is null)
                    {
                        break;
                    }

                    if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase)
                        || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("250-localhost");
                        if (!captured.StartTlsNegotiated)
                        {
                            await writer.WriteLineAsync("250-STARTTLS");
                        }
                        await writer.WriteLineAsync("250 AUTH PLAIN");
                    }
                    else if (line.Equals("STARTTLS", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("220 Ready to start TLS");
                        var sslStream = new SslStream(stream, leaveInnerStreamOpen: false);
                        await sslStream.AuthenticateAsServerAsync(
                            _certificate,
                            clientCertificateRequired: false,
                            enabledSslProtocols: SslProtocols.Tls12 | SslProtocols.Tls13,
                            checkCertificateRevocation: false);
                        captured.StartTlsNegotiated = true;
                        stream = sslStream;
                        reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                        writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                    }
                    else if (line.StartsWith("AUTH PLAIN", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        string payload;
                        if (parts.Length >= 3)
                        {
                            payload = parts[2];
                        }
                        else
                        {
                            await writer.WriteLineAsync("334 ");
                            payload = await reader.ReadLineAsync() ?? string.Empty;
                        }

                        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(payload));
                        var authSegments = decoded.Split('\0');
                        if (authSegments.Length >= 3)
                        {
                            captured.AuthenticatedUsername = authSegments[1];
                            captured.AuthenticatedPassword = authSegments[2];
                            captured.Authenticated = true;
                        }

                        await writer.WriteLineAsync("235 2.7.0 Authentication successful");
                    }
                    else if (line.StartsWith("MAIL FROM:", StringComparison.OrdinalIgnoreCase))
                    {
                        captured.MailFrom = line;
                        await writer.WriteLineAsync("250 2.1.0 Ok");
                    }
                    else if (line.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                    {
                        captured.RcptTo = line;
                        await writer.WriteLineAsync("250 2.1.5 Ok");
                    }
                    else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                        var dataBuilder = new StringBuilder();
                        while (true)
                        {
                            var dataLine = await reader.ReadLineAsync();
                            if (dataLine is null || dataLine == ".")
                            {
                                break;
                            }

                            dataBuilder.AppendLine(dataLine);
                        }

                        captured.RawMessageData = dataBuilder.ToString();
                        await writer.WriteLineAsync("250 2.0.0 Ok: queued");
                    }
                    else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
                    {
                        await writer.WriteLineAsync("221 2.0.0 Bye");
                        break;
                    }
                    else
                    {
                        await writer.WriteLineAsync("250 Ok");
                    }
                }

                _sessionTcs.TrySetResult(captured);
            }
            catch (Exception ex)
            {
                _sessionTcs.TrySetException(ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            if (_acceptTask is not null)
            {
                try
                {
                    await _acceptTask;
                }
                catch
                {
                    // Ignore shutdown errors
                }
            }
        }
    }
}
