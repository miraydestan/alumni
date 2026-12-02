using System.Net;

namespace Alumni.OutServices.Mailing;

/// <summary>
/// Branded HTML email templates for Alumni Tracking System account workflows.
/// </summary>
public static class AccountEmailTemplates
{
    public const string EmailVerificationSubject = "Alumni Tracking System – Verify Your Email Address";
    public const string PasswordResetSubject = "Alumni Tracking System – Reset Your Password";

    public static string BuildEmailVerificationHtml(
        string recipientName,
        string verificationUrl,
        TimeSpan expiresIn)
    {
        var safeName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(recipientName) ? "Member" : recipientName.Trim());
        var safeUrl = WebUtility.HtmlEncode(verificationUrl);
        var expiryText = FormatExpiry(expiresIn);

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8" />
                <title>Verify Your Email Address - Alumni Tracking System</title>
            </head>
            <body style="margin:0;padding:24px;background-color:#F8FAFC;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;color:#1E293B;">
                <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:600px;margin:0 auto;background-color:#FFFFFF;border:1px solid #E2E8F0;border-radius:8px;overflow:hidden;">
                    <tr>
                        <td style="background-color:#111C33;padding:22px 24px;border-bottom:3px solid #DDA83B;">
                            <h1 style="margin:0;font-size:20px;color:#FFFFFF;font-weight:700;letter-spacing:0.02em;">Alumni Tracking System</h1>
                            <p style="margin:4px 0 0;font-size:12px;color:#CBD5E1;text-transform:uppercase;letter-spacing:0.08em;">University Alumni Network &bull; Account Verification</p>
                        </td>
                    </tr>
                    <tr>
                        <td style="padding:28px 24px;">
                            <p style="margin:0 0 12px;font-size:15px;line-height:1.6;">Hello {{safeName}},</p>
                            <p style="margin:0 0 20px;font-size:15px;line-height:1.6;">
                                Thank you for registering with the <strong>Alumni Tracking System</strong>. Please verify your email address to activate your account and sign in to the member portal.
                            </p>
                            <table role="presentation" cellspacing="0" cellpadding="0" style="margin:0 0 22px;">
                                <tr>
                                    <td style="border-radius:6px;background-color:#DDA83B;">
                                        <a href="{{safeUrl}}" style="display:inline-block;padding:12px 24px;font-size:15px;font-weight:600;color:#111C33;text-decoration:none;border-radius:6px;">
                                            Verify Email Address
                                        </a>
                                    </td>
                                </tr>
                            </table>
                            <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background-color:#F8FAFC;border:1px solid #E2E8F0;border-radius:6px;margin-bottom:18px;">
                                <tr>
                                    <td style="padding:12px 16px;font-size:13px;color:#475569;line-height:1.5;">
                                        <strong>Security Notice:</strong> This verification link is single-use and will expire in <strong>{{expiryText}}</strong>.
                                    </td>
                                </tr>
                            </table>
                            <p style="margin:0 0 8px;font-size:13px;color:#64748B;line-height:1.5;">
                                If the button above does not work, copy and paste this link into your browser:
                            </p>
                            <p style="margin:0 0 18px;font-size:12px;color:#1B2A4A;word-break:break-all;">
                                <a href="{{safeUrl}}" style="color:#1B2A4A;">{{safeUrl}}</a>
                            </p>
                            <p style="margin:0;font-size:12px;color:#94A3B8;line-height:1.5;">
                                If you did not create an account on the Alumni Tracking System, you can safely ignore this email.
                            </p>
                        </td>
                    </tr>
                </table>
            </body>
            </html>
            """;
    }

    public static string BuildPasswordResetHtml(
        string recipientName,
        string resetUrl,
        TimeSpan expiresIn)
    {
        var safeName = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(recipientName) ? "Member" : recipientName.Trim());
        var safeUrl = WebUtility.HtmlEncode(resetUrl);
        var expiryText = FormatExpiry(expiresIn);

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
                <meta charset="utf-8" />
                <title>Reset Your Password - Alumni Tracking System</title>
            </head>
            <body style="margin:0;padding:24px;background-color:#F8FAFC;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;color:#1E293B;">
                <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:600px;margin:0 auto;background-color:#FFFFFF;border:1px solid #E2E8F0;border-radius:8px;overflow:hidden;">
                    <tr>
                        <td style="background-color:#111C33;padding:22px 24px;border-bottom:3px solid #DDA83B;">
                            <h1 style="margin:0;font-size:20px;color:#FFFFFF;font-weight:700;letter-spacing:0.02em;">Alumni Tracking System</h1>
                            <p style="margin:4px 0 0;font-size:12px;color:#CBD5E1;text-transform:uppercase;letter-spacing:0.08em;">University Alumni Network &bull; Password Reset</p>
                        </td>
                    </tr>
                    <tr>
                        <td style="padding:28px 24px;">
                            <p style="margin:0 0 12px;font-size:15px;line-height:1.6;">Hello {{safeName}},</p>
                            <p style="margin:0 0 20px;font-size:15px;line-height:1.6;">
                                We received a request to reset the password for your <strong>Alumni Tracking System</strong> account. Click the button below to choose a new password.
                            </p>
                            <table role="presentation" cellspacing="0" cellpadding="0" style="margin:0 0 22px;">
                                <tr>
                                    <td style="border-radius:6px;background-color:#DDA83B;">
                                        <a href="{{safeUrl}}" style="display:inline-block;padding:12px 24px;font-size:15px;font-weight:600;color:#111C33;text-decoration:none;border-radius:6px;">
                                            Reset Password
                                        </a>
                                    </td>
                                </tr>
                            </table>
                            <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="background-color:#F8FAFC;border:1px solid #E2E8F0;border-radius:6px;margin-bottom:18px;">
                                <tr>
                                    <td style="padding:12px 16px;font-size:13px;color:#475569;line-height:1.5;">
                                        <strong>Security Notice:</strong> This password reset link is single-use and will expire in <strong>{{expiryText}}</strong>. For your security, we never send passwords by email.
                                    </td>
                                </tr>
                            </table>
                            <p style="margin:0 0 8px;font-size:13px;color:#64748B;line-height:1.5;">
                                If the button above does not work, copy and paste this link into your browser:
                            </p>
                            <p style="margin:0 0 18px;font-size:12px;color:#1B2A4A;word-break:break-all;">
                                <a href="{{safeUrl}}" style="color:#1B2A4A;">{{safeUrl}}</a>
                            </p>
                            <p style="margin:0;font-size:12px;color:#94A3B8;line-height:1.5;">
                                If you did not request a password reset, you can safely ignore this email—your existing password will remain unchanged.
                            </p>
                        </td>
                    </tr>
                </table>
            </body>
            </html>
            """;
    }

    private static string FormatExpiry(TimeSpan expiresIn)
    {
        if (expiresIn.TotalHours >= 1)
        {
            var hours = (int)Math.Round(expiresIn.TotalHours);
            return hours == 1 ? "1 hour" : $"{hours} hours";
        }

        var minutes = Math.Max(1, (int)Math.Round(expiresIn.TotalMinutes));
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }
}
