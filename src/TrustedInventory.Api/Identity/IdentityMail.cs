using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

/// <summary>Email kinds (docs/enums.md EmailKind).</summary>
public static class EmailKinds
{
    public const string ConfirmEmail = nameof(ConfirmEmail);
    public const string AlreadyRegistered = nameof(AlreadyRegistered);
    public const string ResetPassword = nameof(ResetPassword);
    public const string AuthenticatorReset = nameof(AuthenticatorReset);
}

/// <summary>A rendered identity email.</summary>
public sealed record IdentityMailContent(string Subject, string Text, string Html);

/// <summary>
/// Mail settings (configuration <c>Identity:Mail</c>): SMTP to Mailpit in development or to Resend by opt-in (DEC-111), or Resend's
/// HTTPS API (<c>Transport = resend-api</c>, DEC-124) where the host blocks outbound SMTP.
/// </summary>
public sealed class IdentityMailOptions
{
    /// <summary><c>smtp</c> (default) or <c>resend-api</c>.</summary>
    public string Transport { get; set; } = "smtp";

    /// <summary>Resend API key, for <c>resend-api</c> only; from the secret store, never in a file.</summary>
    public string? ApiKey { get; set; }
    public string ApiUrl { get; set; } = "https://api.resend.com/";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 25;

    /// <summary>STARTTLS (for example Resend on port 587).</summary>
    public bool EnableSsl { get; set; }
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "TrustedInventory";
    public string? ReplyTo { get; set; }
    public int PollSeconds { get; set; } = 5;
}

public interface IIdentityMailTransport
{
    Task SendAsync(string to, IdentityMailContent content, CancellationToken ct);
}

/// <summary>SMTP through System.Net.Mail (no extra package).</summary>
public sealed class SmtpIdentityMailTransport(IdentityMailOptions options) : IIdentityMailTransport
{
    public async Task SendAsync(string to, IdentityMailContent content, CancellationToken ct)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(options.FromAddress, options.FromName),
            Subject = content.Subject,
            Body = content.Text,
            IsBodyHtml = false,
        };
        message.To.Add(new MailAddress(to));
        if (options.ReplyTo is { Length: > 0 } replyTo)
            message.ReplyToList.Add(new MailAddress(replyTo));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(content.Html, null, "text/html"));
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.EnableSsl };
        if (options.UserName is { Length: > 0 } user)
            client.Credentials = new NetworkCredential(user, options.Password);
        await client.SendMailAsync(message, ct);
    }
}

/// <summary>
/// Resend's HTTPS API (POST /emails with the API key as a bearer token), for hosts that block outbound SMTP (DEC-124). A refused or
/// failed request throws, so the outbox retries it with the same back-off as SMTP; the response body is never logged.
/// </summary>
public sealed class ResendApiMailTransport(HttpClient http, IdentityMailOptions options) : IIdentityMailTransport
{
    public async Task SendAsync(string to, IdentityMailContent content, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["from"] = new MailAddress(options.FromAddress, options.FromName).ToString(),
            ["to"] = new[] { new MailAddress(to).Address },
            ["subject"] = content.Subject,
            ["text"] = content.Text,
            ["html"] = content.Html,
        };
        if (options.ReplyTo is { Length: > 0 } replyTo)
            body["reply_to"] = replyTo;
        using var request = new HttpRequestMessage(HttpMethod.Post, "emails") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.ApiKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Resend API refused the message ({(int)response.StatusCode})", null, response.StatusCode);
    }
}

/// <summary>Queues an email in the same unit of work as the change that causes it; the content is encrypted at rest.</summary>
public sealed class IdentityMailOutbox(IdentityDb db, IDataProtectionProvider dataProtection, TimeProvider clock)
{
    public const string Purpose = "TrustedInventory.Identity.Email.v1";

    private readonly IDataProtector _protector = dataProtection.CreateProtector(Purpose);

    public async Task EnqueueAsync(string kind, string recipient, Guid? userId, IdentityMailContent content, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        db.Emails.Add(new IdentityEmail
        {
            Id = Guid.CreateVersion7(),
            CreatedAt = now,
            Kind = kind,
            Recipient = recipient,
            UserId = userId,
            ProtectedContent = _protector.Protect(JsonSerializer.Serialize(content)),
            NextAttemptAt = now,
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>True when the same kind of email went to this user within <paramref name="window"/>, to avoid flooding an inbox.</summary>
    public Task<bool> SentRecentlyAsync(string kind, Guid userId, TimeSpan window, CancellationToken ct = default)
    {
        var since = clock.GetUtcNow() - window;
        return db.Emails.AnyAsync(e => e.Kind == kind && e.UserId == userId && e.CreatedAt > since, ct);
    }
}

/// <summary>
/// Sends queued identity emails (DEC-114). Runs in the API, which already holds the identity keys and login, so the worker never needs
/// them. Several instances can run: each claims rows with FOR UPDATE SKIP LOCKED. Failures back off (1, 2, 4 ... minutes, at most an
/// hour); after 24 hours the content is cleared and the message given up, since its link has expired by then.
/// </summary>
public sealed class IdentityMailer(IServiceScopeFactory scopes, IIdentityMailTransport transport, IDataProtectionProvider dataProtection,
    TimeProvider clock, IdentityMailOptions options, ILogger<IdentityMailer> log) : BackgroundService
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);
    private readonly IDataProtector _protector = dataProtection.CreateProtector(IdentityMailOutbox.Purpose);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.PollSeconds)), clock);
        do
        {
            try
            {
                await SendPendingAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                IdentityMailLog.RoundFailed(log, e);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Sends what is due; returns how many messages were sent.</summary>
    public async Task<int> SendPendingAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDb>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var due = await db.Emails.FromSqlInterpolated($"""
            SELECT * FROM idp.email_outbox
            WHERE sent_at IS NULL AND protected_content IS NOT NULL AND next_attempt_at <= {now}
            ORDER BY created_at LIMIT 20 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        var sent = 0;
        foreach (var email in due)
        {
            if (now - email.CreatedAt > GiveUpAfter)
            {
                email.ProtectedContent = null;
                email.LastError = "Given up after 24 hours; the link it carried has expired.";
                IdentityMailLog.GivenUp(log, email.Id, email.Kind, email.Attempts);
                continue;
            }
            try
            {
                var content = JsonSerializer.Deserialize<IdentityMailContent>(_protector.Unprotect(email.ProtectedContent!))!;
                await transport.SendAsync(email.Recipient, content, ct);
                email.SentAt = clock.GetUtcNow();
                email.ProtectedContent = null;
                email.LastError = null;
                sent++;
            }
            catch (Exception e) when (e is SmtpException or IOException or InvalidOperationException or FormatException or HttpRequestException
                                          || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                email.Attempts++;
                email.NextAttemptAt = now + TimeSpan.FromMinutes(Math.Min(60, Math.Pow(2, email.Attempts - 1)));
                // The error type, SMTP status and underlying cause only (for example a failed name lookup): never the content, which
                // holds a link.
                email.LastError = Describe(e);
                IdentityMailLog.SendFailed(log, email.Id, email.Kind, email.LastError);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return sent;
    }

    /// <summary>"SMTP GeneralFailure (SocketException TryAgain)": the status and the innermost cause, which SmtpClient hides.</summary>
    public static string Describe(Exception e)
    {
        var head = e is SmtpException smtp ? $"SMTP {smtp.StatusCode}" : e.GetType().Name;
        var inner = e.InnerException;
        while (inner?.InnerException is not null)
            inner = inner.InnerException;
        return inner switch
        {
            null => head,
            System.Net.Sockets.SocketException socket => $"{head} (SocketException {socket.SocketErrorCode})",
            _ => $"{head} ({inner.GetType().Name})",
        };
    }
}

/// <summary>Branded text and HTML for identity emails. Every value is HTML-encoded; links are built by the caller from configuration.</summary>
public static class IdentityMailTemplates
{
    public static IdentityMailContent ConfirmEmail(string displayName, string link) => Render(
        "Confirm your email for TrustedInventory",
        displayName,
        "Thanks for creating a TrustedInventory account. Confirm your email address to continue; the link works once, for 24 hours.",
        "Confirm email address", link,
        "If you did not create this account, ignore this email and nothing will happen.");

    public static IdentityMailContent ResetPassword(string displayName, string link) => Render(
        "Reset your TrustedInventory password",
        displayName,
        "We received a request to reset your password. Choose a new one with the link below; it works once, for one hour. You will still need your authenticator app to sign in.",
        "Choose a new password", link,
        "If you did not ask for this, ignore this email: your password stays as it is.");

    public static IdentityMailContent AuthenticatorReset(string displayName, string signInLink) => Render(
        "Your TrustedInventory authenticator was reset",
        displayName,
        "A TrustedInventory administrator removed the authenticator app and recovery codes from your account, as part of account recovery. Every sign-in was ended. The next time you sign in you will set up an authenticator app again.",
        "Sign in", signInLink,
        "If you did not ask for this, contact your TrustedInventory administrator straight away.");

    public static IdentityMailContent AlreadyRegistered(string displayName, string signInLink, string resetLink) => Render(
        "You already have a TrustedInventory account",
        displayName,
        "Someone, probably you, tried to create a TrustedInventory account with this email address. You already have one, so no new account was created.",
        "Sign in", signInLink,
        $"Forgot your password? Reset it here: {resetLink}. If this was not you, you can ignore this email.");

    private static IdentityMailContent Render(string subject, string displayName, string lead, string action, string link, string footer)
    {
        var text = $"Hello {displayName},\n\n{lead}\n\n{action}: {link}\n\n{footer}\n\nTrustedInventory";
        string H(string s) => WebUtility.HtmlEncode(s);
        var html = $"""
            <!doctype html>
            <html lang="en"><body style="margin:0;background:#eef6fd;font-family:Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#0f2a43">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#eef6fd;padding:24px 12px"><tr><td align="center">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="max-width:520px;background:#ffffff;border:1px solid #c9dff2;border-radius:16px">
            <tr><td style="padding:24px 28px 8px;font-size:20px;font-weight:700">TrustedInventory</td></tr>
            <tr><td style="padding:8px 28px;font-size:16px;line-height:1.5">
            <p style="margin:0 0 12px">Hello {H(displayName)},</p>
            <p style="margin:0 0 20px">{H(lead)}</p>
            <p style="margin:0 0 20px"><a href="{H(link)}" style="display:inline-block;background:#0a5fa8;color:#ffffff;text-decoration:none;font-weight:600;padding:12px 20px;border-radius:10px">{H(action)}</a></p>
            <p style="margin:0 0 8px;font-size:13px;color:#46607a">If the button does not work, copy this address into your browser:<br><span style="word-break:break-all">{H(link)}</span></p>
            <p style="margin:16px 0 0;font-size:13px;color:#46607a">{H(footer)}</p>
            </td></tr>
            <tr><td style="padding:16px 28px 24px;font-size:12px;color:#46607a">TrustedInventory: stock you can account for.</td></tr>
            </table></td></tr></table></body></html>
            """;
        return new IdentityMailContent(subject, text, html);
    }
}

/// <summary>Mail log lines: ids, kinds and error types only, never recipients or content (DEC-079).</summary>
internal static partial class IdentityMailLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Identity mail round failed")]
    public static partial void RoundFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Identity email {EmailId} ({Kind}) was given up after {Attempts} attempts")]
    public static partial void GivenUp(ILogger logger, Guid emailId, string kind, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Identity email {EmailId} ({Kind}) failed: {Error}")]
    public static partial void SendFailed(ILogger logger, Guid emailId, string kind, string? error);
}
