using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TrustedInventory.Api.Identity;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Identity;

/// <summary>
/// Accounts in the in-house identity (DEC-114 stage 3) on real PostgreSQL: registration and email confirmation before any token,
/// authenticator enrolment with recovery codes, the security summary, password change and new recovery codes, and the email outbox.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed partial class AccountRegistrationTests(ApiFixture fx)
{
    private const string Password = "a-long-registration-password";

    [Fact]
    [Trait("Requirement", "IDN-002")]
    [Trait("Requirement", "IDN-003")]
    [Trait("Requirement", "IDN-007")]
    [Trait("Requirement", "AT-IDN-01")]
    [Trait("Requirement", "ONB-001")]
    public async Task A_new_account_confirms_its_email_and_enrols_an_authenticator_before_it_gets_any_token()
    {
        var browser = new IdentityBrowser(fx);
        var (userName, email) = NewNames();
        var registered = await browser.PostAsync("/api/v1/account/registrations",
            new { username = userName, email, displayName = "New Person", password = Password, returnTo = "/signup" });
        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        Assert.Equal("VerifyEmail", await IdentityBrowser.StepAsync(registered));

        // Not confirmed: the password is right but no sign-in starts and the authorization endpoint sends the browser to log in.
        Assert.Equal("VerifyEmail", await IdentityBrowser.StepAsync(await browser.PasswordAsync(userName, Password)));
        Assert.Null(await browser.AuthorizeAsync(IdentityBrowser.Pkce.Create()));

        // Queued encrypted, then sent and cleared.
        var queued = await OutboxAsync(email);
        Assert.Single(queued);
        Assert.NotNull(queued[0].Content);
        Assert.DoesNotContain("verify-email", queued[0].Content!, StringComparison.Ordinal);
        await SendMailAsync();
        var sent = await OutboxAsync(email);
        Assert.NotNull(sent[0].SentAt);
        Assert.Null(sent[0].Content);

        var link = fx.Mail.LinkIn(email, "Confirm your email");
        Assert.Equal(ApiFixture.WebAppUrl + "/verify-email", link.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(link.Query);
        Assert.Equal("/signup", query["return"].ToString());
        var confirm = new { userId = query["user"].ToString(), token = query["token"].ToString() };
        var confirmed = await browser.PostAsync("/api/v1/account/email-confirmations", confirm);
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("SignIn", await IdentityBrowser.StepAsync(confirmed));
        var again = await browser.PostAsync("/api/v1/account/email-confirmations", confirm);
        Assert.Equal("LINK_INVALID", await CodeOf(again));

        // Enrolment: same key on a reload, a wrong code refused, the right one returns ten recovery codes and completes the sign-in.
        Assert.Equal("EnrolAuthenticator", await IdentityBrowser.StepAsync(await browser.PasswordAsync(userName, Password)));
        var setup = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/authenticator-setup");
        var reload = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/authenticator-setup");
        Assert.Equal(setup.GetProperty("sharedKey").GetString(), reload.GetProperty("sharedKey").GetString());
        var uri = setup.GetProperty("otpauthUri").GetString()!;
        Assert.StartsWith("otpauth://totp/TrustedInventory%3A" + userName + "?secret=", uri, StringComparison.Ordinal);
        var key = Totp.FromBase32(setup.GetProperty("sharedKey").GetString()!.Replace(" ", "", StringComparison.Ordinal));
        Assert.Equal("INVALID_CREDENTIALS", await CodeOf(await browser.PostAsync("/api/v1/account/authenticator", new { code = Totp.Code(key, stepOffset: 10) })));
        var enrolled = await browser.PostAsync("/api/v1/account/authenticator", new { code = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        var codes = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToList();
        Assert.Equal(10, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches(RecoveryCodePattern(), c));

        var (access, _) = await browser.TokensAsync();
        var api = Bearer(access);
        var security = await api.GetFromJsonAsync<JsonElement>("/api/v1/account/security");
        Assert.True(security.GetProperty("emailConfirmed").GetBoolean());
        Assert.True(security.GetProperty("authenticatorEnrolled").GetBoolean());
        Assert.Equal(10, security.GetProperty("recoveryCodesLeft").GetInt32());

        var events = await EventTypesAsync(Guid.Parse(confirm.userId));
        Assert.Contains("AccountRegistered", events);
        Assert.Contains("EmailConfirmed", events);
        Assert.Contains("AuthenticatorEnrolled", events);
    }

    [Fact]
    [Trait("Requirement", "IDN-002")]
    [Trait("Requirement", "IDN-004")]
    public async Task Registration_never_reveals_which_emails_have_accounts_and_checks_every_field()
    {
        var browser = new IdentityBrowser(fx);
        var (userName, email) = NewNames();
        Assert.Equal(HttpStatusCode.Accepted, (await Register(browser, userName, email)).StatusCode);

        // A taken username is 409 whatever the email; a registered email is the same 202 with a notice to its owner, no new account.
        Assert.Equal("USERNAME_TAKEN", await CodeOf(await Register(browser, userName, NewNames().Email)));
        var (otherName, _) = NewNames();
        var sameEmail = await Register(browser, otherName, email);
        Assert.Equal(HttpStatusCode.Accepted, sameEmail.StatusCode);
        Assert.Equal("VerifyEmail", await IdentityBrowser.StepAsync(sameEmail));
        await SendMailAsync();
        Assert.Contains(fx.Mail.To(email), m => m.Subject.StartsWith("You already have", StringComparison.Ordinal));
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM idp.\"user\" WHERE normalized_email = upper(@e)", ("e", email)));

        var (name3, email3) = NewNames();
        var shortPassword = await browser.PostAsync("/api/v1/account/registrations", new { username = name3, email = email3, displayName = "X", password = "short" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, shortPassword.StatusCode);
        Assert.Equal("password", await FirstErrorFieldAsync(shortPassword));
        var passwordIsName = await browser.PostAsync("/api/v1/account/registrations",
            new { username = "longusername1234", email = email3, displayName = "X", password = "longusername1234" });
        Assert.Equal("password", await FirstErrorFieldAsync(passwordIsName));
        var badName = await browser.PostAsync("/api/v1/account/registrations", new { username = "-x", email = email3, displayName = "X", password = Password });
        Assert.Equal("username", await FirstErrorFieldAsync(badName));
    }

    [Fact]
    [Trait("Requirement", "IDN-002")]
    [Trait("Requirement", "NFR-MONITOR")]
    public void A_failed_send_records_the_underlying_cause_that_SmtpClient_hides()
    {
        // A name lookup that fails on the way to the relay: SmtpClient reports only GeneralFailure.
        var dns = new System.Net.Mail.SmtpException("Failure sending mail.",
            new System.Net.WebException("x", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.TryAgain)));
        Assert.Equal("SMTP GeneralFailure (SocketException TryAgain)", IdentityMailer.Describe(dns));
        Assert.Equal("SMTP MailboxUnavailable", IdentityMailer.Describe(new System.Net.Mail.SmtpException(System.Net.Mail.SmtpStatusCode.MailboxUnavailable)));
        Assert.Equal("IOException (TimeoutException)", IdentityMailer.Describe(new IOException("x", new TimeoutException())));
    }

    [Fact]
    [Trait("Requirement", "IDN-002")]
    [Trait("Requirement", "IDN-004")]
    public async Task Resending_the_confirmation_answers_alike_and_mails_only_an_unconfirmed_account()
    {
        var browser = new IdentityBrowser(fx);
        var unknown = $"nobody-{Guid.NewGuid():N}@example.invalid";
        Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync("/api/v1/account/email-confirmations/resend", new { email = unknown })).StatusCode);
        var (userName, email) = NewNames();
        await Register(browser, userName, email);
        await SendMailAsync();
        await SetCreatedEarlierAsync(email); // past the one-minute resend pause
        Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync("/api/v1/account/email-confirmations/resend", new { email })).StatusCode);
        await SendMailAsync();
        Assert.Empty(fx.Mail.To(unknown));
        Assert.Equal(2, fx.Mail.To(email).Count(m => m.Subject.StartsWith("Confirm your email", StringComparison.Ordinal)));
    }

    [Fact]
    [Trait("Requirement", "IDN-004")]
    [Trait("Requirement", "IDN-007")]
    public async Task Changing_the_password_needs_the_current_one_and_ends_existing_sign_in_sessions()
    {
        var (browser, userName, _, access, _) = await EnrolledAccountAsync();
        var api = Bearer(access);
        var wrong = await api.PostAsJsonAsync("/api/v1/account/password", new { currentPassword = "not-it-at-all", newPassword = "another-long-password" });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        var changed = await api.PostAsJsonAsync("/api/v1/account/password", new { currentPassword = Password, newPassword = "another-long-password" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        // The browser's earlier complete sign-in no longer yields codes; the new password works.
        Assert.Null(await browser.AuthorizeAsync(IdentityBrowser.Pkce.Create()));
        var fresh = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal("SecondFactor", await IdentityBrowser.StepAsync(await fresh.PasswordAsync(userName, "another-long-password")));
    }

    [Fact]
    [Trait("Requirement", "IDN-003")]
    [Trait("Requirement", "IAM-004")]
    public async Task New_recovery_codes_need_a_fresh_reauthentication_and_void_the_old_ones()
    {
        var (_, userName, key, access, oldCode) = await EnrolledAccountAsync();
        var api = Bearer(access);
        Assert.Equal(HttpStatusCode.Forbidden, (await api.PostAsJsonAsync("/api/v1/account/recovery-codes", new { reauthToken = "not-a-real-token-at-all" })).StatusCode);

        // A fresh sign-in (prompt=login) gives the ID token that counts as re-authentication.
        var reauth = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.OK, (await reauth.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reauth.CodeAsync(Totp.Code(key, stepOffset: 1))).StatusCode);
        var (_, idToken) = await reauth.TokensAsync();
        var renewed = await api.PostAsJsonAsync("/api/v1/account/recovery-codes", new { reauthToken = idToken });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        var newCodes = (await renewed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codes").EnumerateArray().Select(c => c.GetString()!).ToList();

        var old = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.OK, (await old.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal("INVALID_CREDENTIALS", await CodeOf(await old.PostAsync("/api/v1/account/sign-in/second-factor", new { recoveryCode = oldCode })));
        Assert.Equal(HttpStatusCode.OK, (await old.PostAsync("/api/v1/account/sign-in/second-factor", new { recoveryCode = newCodes[0] })).StatusCode);
    }

    [Fact]
    [Trait("Requirement", "IDN-002")]
    public async Task A_failed_send_backs_off_and_keeps_the_content_encrypted_until_it_goes_out()
    {
        var browser = new IdentityBrowser(fx);
        var (userName, email) = NewNames();
        await Register(browser, userName, email);
        fx.Mail.Fail = true;
        try
        {
            await SendMailAsync();
        }
        finally
        {
            fx.Mail.Fail = false;
        }
        var failed = (await OutboxAsync(email)).Single();
        Assert.Null(failed.SentAt);
        Assert.Equal(1, failed.Attempts);
        Assert.NotNull(failed.Content);
        Assert.Equal("InvalidOperationException", failed.LastError);
        Assert.True(failed.NextAttemptAt > DateTimeOffset.UtcNow);

        await ExecAsync("UPDATE idp.email_outbox SET next_attempt_at = now() WHERE recipient = @e", ("e", email));
        await SendMailAsync();
        var sent = (await OutboxAsync(email)).Single();
        Assert.NotNull(sent.SentAt);
        Assert.Null(sent.Content);
    }

    private sealed record OutboxRow(string? Content, DateTimeOffset? SentAt, int Attempts, string? LastError, DateTimeOffset NextAttemptAt);

    /// <summary>A registered, confirmed and enrolled account, signed in on the returned browser, with an access token.</summary>
    private async Task<(IdentityBrowser Browser, string UserName, byte[] Key, string Access, string RecoveryCode)> EnrolledAccountAsync()
    {
        var browser = new IdentityBrowser(fx);
        var (userName, email) = NewNames();
        await Register(browser, userName, email);
        await SendMailAsync();
        var q = QueryHelpers.ParseQuery(fx.Mail.LinkIn(email, "Confirm your email").Query);
        await browser.PostAsync("/api/v1/account/email-confirmations", new { userId = q["user"].ToString(), token = q["token"].ToString() });
        await browser.PasswordAsync(userName, Password);
        var setup = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/authenticator-setup");
        var key = Totp.FromBase32(setup.GetProperty("sharedKey").GetString()!.Replace(" ", "", StringComparison.Ordinal));
        var enrolled = await browser.PostAsync("/api/v1/account/authenticator", new { code = Totp.Code(key) });
        var recovery = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codes")[0].GetString()!;
        var (access, _) = await browser.TokensAsync();
        return (browser, userName, key, access, recovery);
    }

    private static Task<HttpResponseMessage> Register(IdentityBrowser browser, string userName, string email) =>
        browser.PostAsync("/api/v1/account/registrations", new { username = userName, email, displayName = "Test Person", password = Password });

    private static (string UserName, string Email) NewNames()
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        return ($"reg-{id}", $"reg-{id}@example.invalid");
    }

    private HttpClient Bearer(string access)
    {
        var api = fx.Factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return api;
    }

    private Task<int> SendMailAsync() => fx.Factory.Services.GetRequiredService<IdentityMailer>().SendPendingAsync(CancellationToken.None);

    private async Task<List<OutboxRow>> OutboxAsync(string email)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT protected_content, sent_at, attempts, last_error, next_attempt_at FROM idp.email_outbox WHERE recipient = @e ORDER BY created_at", conn);
        cmd.Parameters.AddWithValue("e", email);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<OutboxRow>();
        while (await r.ReadAsync())
            rows.Add(new OutboxRow(r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateTimeOffset>(1), r.GetInt32(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.GetFieldValue<DateTimeOffset>(4)));
        return rows;
    }

    private Task SetCreatedEarlierAsync(string email) =>
        ExecAsync("UPDATE idp.email_outbox SET created_at = created_at - interval '5 minutes' WHERE recipient = @e", ("e", email));

    private async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in parameters)
            cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in parameters)
            cmd.Parameters.AddWithValue(n, v);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<List<string>> EventTypesAsync(Guid userId)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT event_type FROM idp.security_event WHERE user_id = @id", conn);
        cmd.Parameters.AddWithValue("id", userId);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<string>();
        while (await r.ReadAsync())
            list.Add(r.GetString(0));
        return list;
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static async Task<string?> FirstErrorFieldAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors")[0].GetProperty("field").GetString();

    [GeneratedRegex("^[A-Z0-9]{5}-[A-Z0-9]{5}$")]
    private static partial Regex RecoveryCodePattern();
}
