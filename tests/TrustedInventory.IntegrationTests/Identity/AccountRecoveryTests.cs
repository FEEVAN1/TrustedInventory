using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TrustedInventory.Api.Identity;
using TrustedInventory.Infrastructure.Identity;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Identity;

/// <summary>
/// Account recovery in the in-house identity (DEC-114 stage 4) on real PostgreSQL: the emailed password reset (IDN-005) and the
/// authenticator reset by a platform administrator (IDN-006), with their security events (IDN-007).
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class AccountRecoveryTests(ApiFixture fx)
{
    private const string Password = "a-long-recovery-password";

    [Fact]
    [Trait("Requirement", "IDN-005")]
    [Trait("Requirement", "IDN-007")]
    [Trait("Requirement", "AT-IDN-01")]
    public async Task A_forgotten_password_is_reset_once_by_emailed_link_and_ends_every_session()
    {
        var (userName, email, key, id) = await NewAccountAsync();
        var signedIn = new IdentityBrowser(fx);
        await signedIn.SignInAsync(userName, Password, key);

        var browser = new IdentityBrowser(fx);
        var unknown = $"nobody-{Guid.NewGuid():N}@example.invalid";
        Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync("/api/v1/account/password-reset-requests", new { email = unknown })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await browser.PostAsync("/api/v1/account/password-reset-requests", new { email })).StatusCode);
        await SendMailAsync();
        Assert.Empty(fx.Mail.To(unknown));
        var link = fx.Mail.LinkIn(email, "Reset your TrustedInventory password");
        Assert.Equal(ApiFixture.WebAppUrl + "/reset-password", link.GetLeftPart(UriPartial.Path));
        var q = QueryHelpers.ParseQuery(link.Query);

        // Lock the account first: the reset lifts the lockout, since the email proved who is asking.
        for (var i = 0; i < 5; i++)
            await browser.PasswordAsync(userName, "wrong-password-attempt");
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PasswordAsync(userName, Password)).StatusCode);

        var tooShort = await browser.PostAsync("/api/v1/account/password-resets", new { userId = q["user"].ToString(), token = q["token"].ToString(), newPassword = "short" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooShort.StatusCode);
        Assert.Equal("newPassword", (await tooShort.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors")[0].GetProperty("field").GetString());
        var reset = await browser.PostAsync("/api/v1/account/password-resets", new { userId = q["user"].ToString(), token = q["token"].ToString(), newPassword = "a-brand-new-long-password" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal("SignIn", await IdentityBrowser.StepAsync(reset));
        var reused = await browser.PostAsync("/api/v1/account/password-resets", new { userId = q["user"].ToString(), token = q["token"].ToString(), newPassword = "yet-another-long-password" });
        Assert.Equal("LINK_INVALID", (await reused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        // The earlier sign-in no longer yields codes; the old password fails, the new one leads to the second factor.
        Assert.Null(await signedIn.AuthorizeAsync(IdentityBrowser.Pkce.Create()));
        var fresh = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fresh.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal("SecondFactor", await IdentityBrowser.StepAsync(await fresh.PasswordAsync(userName, "a-brand-new-long-password")));

        var events = await EventsAsync(id);
        Assert.Contains(events, e => e.Type == "PasswordResetRequested");
        Assert.Contains(events, e => e.Type == "PasswordReset");
    }

    [Fact]
    [Trait("Requirement", "IDN-006")]
    [Trait("Requirement", "IDN-007")]
    [Trait("Requirement", "IAM-004")]
    public async Task A_platform_administrator_resets_an_authenticator_with_reauthentication_and_a_reason()
    {
        var (userName, email, key, id) = await NewAccountAsync();
        var signedIn = new IdentityBrowser(fx);
        await signedIn.SignInAsync(userName, Password, key);

        var admin = fx.Client(SeedData.PlatformAdmin, tenantId: null);
        var found = await admin.GetFromJsonAsync<JsonElement>($"/platform/v1/users?search={userName}");
        var row = Assert.Single(found.GetProperty("items").EnumerateArray());
        Assert.Equal(id.ToString(), row.GetProperty("id").GetString());
        Assert.True(row.GetProperty("authenticatorEnrolled").GetBoolean());
        Assert.Equal(10, row.GetProperty("recoveryCodesLeft").GetInt32());
        var version = row.GetProperty("version").GetInt32();
        var notAdmin = fx.Client(fx.Seed.A.Admin, tenantId: null);
        Assert.Equal(HttpStatusCode.Forbidden, (await notAdmin.GetAsync("/platform/v1/users")).StatusCode);

        var path = $"/platform/v1/users/{id}/authenticator-reset";
        var reauth = TestTokens.Issue(SeedData.PlatformAdmin);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await admin.PostAsJsonAsync(path, new { reason = "Phone lost", reauthToken = reauth })).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Send(admin, path, version + 1, new { reason = "Phone lost", reauthToken = reauth })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(admin, path, version, new { reason = " ", reauthToken = reauth })).StatusCode);
        var badReauth = await Send(admin, path, version, new { reason = "Phone lost", reauthToken = "not-a-real-token-at-all" });
        Assert.Equal("REAUTH_REQUIRED", (await badReauth.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        // Never one's own account: the seeded platform-admin account tries its own authenticator.
        var self = fx.Client(ApiFixture.SyntheticPlatformAdmin, tenantId: null);
        var own = await Send(self, $"/platform/v1/users/{ApiFixture.SyntheticPlatformAdmin}/authenticator-reset", 1,
            new { reason = "Mine", reauthToken = TestTokens.Issue(ApiFixture.SyntheticPlatformAdmin) });
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);

        var reset = await Send(admin, path, version, new { reason = "Phone and recovery codes lost; identity checked by video call", reauthToken = reauth });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        var after = await reset.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(version + 1, after.GetProperty("version").GetInt32());
        Assert.Equal($"\"{version + 1}\"", reset.Headers.ETag!.Tag);
        Assert.False(after.GetProperty("authenticatorEnrolled").GetBoolean());
        Assert.Equal(0, after.GetProperty("recoveryCodesLeft").GetInt32());

        // Sessions ended; the old code no longer helps; the next sign-in enrols a new authenticator.
        Assert.Null(await signedIn.AuthorizeAsync(IdentityBrowser.Pkce.Create()));
        var next = new IdentityBrowser(fx);
        Assert.Equal("EnrolAuthenticator", await IdentityBrowser.StepAsync(await next.PasswordAsync(userName, Password)));

        var resetEvent = Assert.Single(await EventsAsync(id), e => e.Type == "AuthenticatorReset");
        Assert.Equal(SeedData.PlatformAdmin, resetEvent.Actor);
        Assert.StartsWith("Phone and recovery codes lost", resetEvent.Reason, StringComparison.Ordinal);
        await SendMailAsync();
        Assert.Contains(fx.Mail.To(email), m => m.Subject == "Your TrustedInventory authenticator was reset");
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string path, int version, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return client.SendAsync(request);
    }

    /// <summary>A confirmed account with an enrolled authenticator and ten recovery codes, created directly in the store.</summary>
    private async Task<(string UserName, string Email, byte[] Key, Guid Id)> NewAccountAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
        var store = scope.ServiceProvider.GetRequiredService<IUserStore<AccountUser>>();
        var name = "rec-" + Guid.NewGuid().ToString("N")[..12];
        var user = new AccountUser
        {
            Id = Guid.CreateVersion7(),
            UserName = name,
            Email = $"{name}@example.invalid",
            EmailConfirmed = true,
            DisplayName = "Recovery Test",
            CreatedAt = DateTimeOffset.UtcNow,
            LockoutEnabled = true,
        };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        var key = RandomNumberGenerator.GetBytes(20);
        await ((IUserAuthenticatorKeyStore<AccountUser>)store).SetAuthenticatorKeyAsync(user, IdentityStartup.Base32(key), CancellationToken.None);
        await ((IUserTwoFactorRecoveryCodeStore<AccountUser>)store).ReplaceCodesAsync(user,
            Enumerable.Range(0, 10).Select(i => $"AAAA{i}-BBBB{i}"), CancellationToken.None);
        user.TwoFactorEnabled = true;
        Assert.True((await users.UpdateAsync(user)).Succeeded);
        return (name, user.Email, key, user.Id);
    }

    private Task<int> SendMailAsync() => fx.Factory.Services.GetRequiredService<IdentityMailer>().SendPendingAsync(CancellationToken.None);

    private sealed record Event(string Type, string? Actor, string? Reason);

    private async Task<List<Event>> EventsAsync(Guid userId)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT event_type, actor_subject, reason FROM idp.security_event WHERE user_id = @id", conn);
        cmd.Parameters.AddWithValue("id", userId);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<Event>();
        while (await r.ReadAsync())
            list.Add(new Event(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        return list;
    }
}
