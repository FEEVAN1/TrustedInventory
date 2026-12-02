using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TrustedInventory.Api.Http;
using TrustedInventory.Api.Identity;
using TrustedInventory.Application.Administration;
using TrustedInventory.Application.Errors;
using TrustedInventory.Infrastructure.Identity;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Identity;

/// <summary>
/// The in-house issuer (DEC-114 stage 2) on real PostgreSQL: the sign-in steps, the authorization code flow with PKCE, the tokens the
/// API and the re-authentication check accept, lockout, code reuse, recovery codes, how secrets are stored, and the isolation of the
/// identity schema.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class IdentityServerTests(ApiFixture fx)
{
    private static readonly byte[] SeededKey = Encoding.UTF8.GetBytes(ApiFixture.SyntheticOtpSecret);
    private static readonly Guid Alice = Guid.Parse("00000000-0000-4000-8000-000000000002");

    /// <summary>
    /// The production budget of the anonymous identity routes (DEC-115): 120 requests a minute per address unless configured, then
    /// 429 RATE_LIMITED. The fixture raises every budget, so this host uses the default value explicitly. The window starts with the
    /// first request, so these quick requests all fall in one window.
    /// </summary>
    [Fact]
    [Trait("Requirement", "IDN-004")]
    public async Task Sign_in_routes_allow_120_requests_a_minute_per_address_by_default()
    {
        Assert.Equal(120, TenantRateLimits.DefaultAccountPerMinute);
        using var factory = fx.Factory.WithWebHostBuilder(web =>
            web.UseSetting("RateLimit:AccountPerMinute", TenantRateLimits.DefaultAccountPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var client = factory.CreateClient();
        for (var i = 0; i < TenantRateLimits.DefaultAccountPerMinute; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/account/session")).StatusCode);
        var refused = await client.GetAsync("/api/v1/account/session");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("RATE_LIMITED", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    [Trait("Requirement", "IDN-001")]
    [Trait("Requirement", "IAM-002")]
    [Trait("Requirement", "IAM-004")]
    [Trait("Requirement", "AT-IDN-01")]
    public async Task A_signed_in_user_gets_tokens_the_api_and_the_reauthentication_check_accept()
    {
        var (userName, key, id) = await NewUserAsync();
        var browser = new IdentityBrowser(fx);
        await browser.SignInAsync(userName, Password, key);
        var (access, idToken) = await browser.TokensAsync();

        var claims = IdentityBrowser.Claims(access);
        Assert.Equal(ApiFixture.IdentityIssuer, claims.GetProperty("iss").GetString());
        Assert.Equal(id.ToString(), claims.GetProperty("sub").GetString());
        Assert.Contains("trustedinventory-api", Audiences(claims));
        Assert.Equal(["otp", "pwd"], claims.GetProperty("amr").EnumerateArray().Select(a => a.GetString()).Order());
        Assert.True(claims.GetProperty("auth_time").GetInt64() > DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds());
        Assert.True(claims.GetProperty("email_verified").GetBoolean());

        // The API accepts the access token (issuer, audience, key, MFA policy).
        var api = fx.Factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        var me = await api.GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal(id.ToString(), me.GetProperty("subject").GetString());

        // The ID token works as a re-authentication for its own user only (DEC-009).
        var reauth = fx.Factory.Services.GetRequiredService<IReauthVerifier>();
        Assert.Equal(32, (await reauth.VerifyAsync(idToken, id.ToString(), CancellationToken.None)).Length);
        var other = await Assert.ThrowsAsync<AppException>(() => reauth.VerifyAsync(idToken, Alice.ToString(), CancellationToken.None));
        Assert.Equal(ErrorCode.ReauthRequired, other.Code);
    }

    [Fact]
    [Trait("Requirement", "IDN-001")]
    public async Task Authorize_sends_an_unsigned_or_forced_browser_to_the_login_page_without_looping()
    {
        var browser = new IdentityBrowser(fx);
        var pkce = IdentityBrowser.Pkce.Create();
        var anonymous = await browser.Http.GetAsync(IdentityBrowser.AuthorizeUrl(pkce));
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.StartsWith(ApiFixture.LoginUrl + "?return=", anonymous.Headers.Location!.AbsoluteUri, StringComparison.Ordinal);

        // Signed in, prompt=login and max_age=0 still ask for a fresh sign-in, and the way back no longer asks for it.
        var (userName, key, _) = await NewUserAsync();
        await browser.SignInAsync(userName, Password, key);
        Assert.NotNull(await browser.AuthorizeAsync(pkce));
        var forced = await browser.Http.GetAsync(IdentityBrowser.AuthorizeUrl(pkce,
            extra: new Dictionary<string, string?> { ["prompt"] = "login", ["max_age"] = "0" }));
        Assert.Equal(HttpStatusCode.Redirect, forced.StatusCode);
        var login = forced.Headers.Location!;
        Assert.StartsWith(ApiFixture.LoginUrl, login.AbsoluteUri, StringComparison.Ordinal);
        var back = QueryHelpers.ParseQuery(login.Query)["return"].ToString();
        Assert.StartsWith(ApiFixture.IdentityIssuer + "connect/authorize?", back, StringComparison.Ordinal);
        Assert.DoesNotContain("prompt=", back, StringComparison.Ordinal);
        Assert.DoesNotContain("max_age=", back, StringComparison.Ordinal);
        Assert.Contains("code_challenge=", back, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "IDN-001")]
    [Trait("Requirement", "SEC-INPUT")]
    public async Task A_wrong_pkce_verifier_or_unregistered_redirect_is_refused()
    {
        var (userName, key, _) = await NewUserAsync();
        var browser = new IdentityBrowser(fx);
        await browser.SignInAsync(userName, Password, key);
        var pkce = IdentityBrowser.Pkce.Create();
        var code = await browser.AuthorizeAsync(pkce);
        var wrong = await browser.TokenResponseAsync(code!, IdentityBrowser.Pkce.Create().Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_grant", (await wrong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Only S256: a plain challenge is refused and the discovery document does not offer it.
        var plain = await browser.Http.GetAsync(IdentityBrowser.AuthorizeUrl(IdentityBrowser.Pkce.Create(),
            extra: new Dictionary<string, string?> { ["code_challenge_method"] = "plain" }));
        Assert.False(plain.Headers.Location?.Query.Contains("code=", StringComparison.Ordinal) ?? false);
        var discovery = await browser.Http.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");
        Assert.Equal(["S256"], discovery.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(m => m.GetString()));

        var foreign = await browser.Http.GetAsync(IdentityBrowser.AuthorizeUrl(IdentityBrowser.Pkce.Create(), "https://attacker.example/cb"));
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);

        var noPkce = await browser.Http.GetAsync(QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = ApiFixture.WebClientId, ["response_type"] = "code", ["scope"] = "openid", ["redirect_uri"] = ApiFixture.WebRedirectUri,
        }));
        Assert.False(noPkce.Headers.Location?.AbsoluteUri.Contains("code=", StringComparison.Ordinal) ?? false);
    }

    [Fact]
    [Trait("Requirement", "IDN-004")]
    [Trait("Requirement", "IDN-007")]
    public async Task Wrong_details_all_answer_alike_and_five_failures_lock_the_account()
    {
        var (userName, key, id) = await NewUserAsync();
        var browser = new IdentityBrowser(fx);
        var unknown = await browser.PasswordAsync("nobody-" + Guid.NewGuid().ToString("N")[..8], Password);
        var wrong = await browser.PasswordAsync(userName, "not-the-password-at-all");
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        var unknownCode = await CodeOf(unknown);
        Assert.Equal(unknownCode, await CodeOf(wrong));
        Assert.Equal("INVALID_CREDENTIALS", unknownCode);

        // A wrong code counts too: password right, code wrong.
        Assert.Equal(HttpStatusCode.OK, (await browser.PasswordAsync(userName, Password)).StatusCode);
        var badCode = await browser.CodeAsync(Totp.Code(key, stepOffset: 10));
        Assert.Equal("INVALID_CREDENTIALS", await CodeOf(badCode));
        HttpResponseMessage last = badCode;
        for (var i = 0; i < 3; i++)
            last = await browser.PasswordAsync(userName, "still-not-the-password");
        Assert.Equal(HttpStatusCode.Forbidden, last.StatusCode);
        Assert.Equal("ACCOUNT_LOCKED", await CodeOf(last));
        // Locked: even the right password is refused.
        Assert.Equal("ACCOUNT_LOCKED", await CodeOf(await browser.PasswordAsync(userName, Password)));

        var events = await EventTypesAsync(id);
        Assert.Contains(SecurityEventTypes.SignInFailed, events);
        Assert.Contains(SecurityEventTypes.AccountLocked, events);
    }

    [Fact]
    [Trait("Requirement", "IDN-003")]
    public async Task An_accepted_code_is_refused_a_second_time_and_a_recovery_code_works_once()
    {
        var (userName, key, id) = await NewUserAsync();
        var code = Totp.Code(key);
        var first = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.OK, (await first.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.CodeAsync(code)).StatusCode);
        var second = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.OK, (await second.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal("INVALID_CREDENTIALS", await CodeOf(await second.CodeAsync(code)));

        string recovery;
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            var user = (await users.FindByIdAsync(id.ToString()))!;
            await users.ResetAccessFailedCountAsync(user);
            recovery = (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))!.First();
        }
        var withRecovery = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.OK, (await withRecovery.PasswordAsync(userName, Password)).StatusCode);
        var used = await withRecovery.PostAsync("/api/v1/account/sign-in/second-factor", new { recoveryCode = recovery.ToLowerInvariant() });
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        var (access, _) = await withRecovery.TokensAsync();
        Assert.Contains("mfa", IdentityBrowser.Claims(access).GetProperty("amr").EnumerateArray().Select(a => a.GetString()));

        var again = new IdentityBrowser(fx);
        Assert.Equal(HttpStatusCode.OK, (await again.PasswordAsync(userName, Password)).StatusCode);
        Assert.Equal("INVALID_CREDENTIALS", await CodeOf(await again.PostAsync("/api/v1/account/sign-in/second-factor", new { recoveryCode = recovery })));
        Assert.Contains(SecurityEventTypes.RecoveryCodeUsed, await EventTypesAsync(id));
    }

    [Fact]
    [Trait("Requirement", "IDN-004")]
    public async Task Sign_in_steps_answer_only_this_platforms_browser_and_need_the_cookie()
    {
        var browser = new IdentityBrowser(fx);
        var noHeader = await browser.PostAsync("/api/v1/account/sign-in", new { login = "alice", password = ApiFixture.SyntheticPassword }, browserHeader: false);
        Assert.Equal(HttpStatusCode.Forbidden, noHeader.StatusCode);
        var foreignOrigin = await browser.PostAsync("/api/v1/account/sign-in", new { login = "alice", password = ApiFixture.SyntheticPassword },
            origin: "https://attacker.example");
        Assert.Equal(HttpStatusCode.Forbidden, foreignOrigin.StatusCode);
        var noCookie = await browser.CodeAsync("123456");
        Assert.Equal(HttpStatusCode.Unauthorized, noCookie.StatusCode);

        var session = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/session");
        Assert.False(session.GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    [Trait("Requirement", "IDN-001")]
    [Trait("Requirement", "IDN-003")]
    public async Task The_synthetic_super_admin_sets_up_an_authenticator_on_first_sign_in()
    {
        // No shared seed: after the password the next step is setting up an authenticator, not entering a code (DEC-119).
        var browser = new IdentityBrowser(fx);
        Assert.Equal("EnrolAuthenticator", await IdentityBrowser.StepAsync(await browser.PasswordAsync("super-admin", ApiFixture.SyntheticPassword)));
        var setup = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/authenticator-setup");
        var key = Totp.FromBase32(setup.GetProperty("sharedKey").GetString()!.Replace(" ", "", StringComparison.Ordinal));
        // A code from the shared development seed is not this account's authenticator; its own key's code enrols it.
        Assert.NotEqual(HttpStatusCode.OK, (await browser.PostAsync("/api/v1/account/authenticator", new { code = Totp.Code(SeededKey) })).StatusCode);
        var enrolled = await browser.PostAsync("/api/v1/account/authenticator", new { code = Totp.Code(key) });
        Assert.Equal(HttpStatusCode.OK, enrolled.StatusCode);
        Assert.Equal(10, (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codes").GetArrayLength());
    }

    [Fact]
    [Trait("Requirement", "IDN-001")]
    public async Task A_seeded_synthetic_user_signs_in_with_the_development_password_and_seed()
    {
        var browser = new IdentityBrowser(fx);
        var first = await browser.PasswordAsync("quinn", ApiFixture.SyntheticPassword);
        Assert.Equal("SecondFactor", await IdentityBrowser.StepAsync(first));
        // The browser tests compute codes from the raw seed (web/e2e/support.ts); a code one step ahead avoids colliding with
        // another test's accepted code for the same seed.
        var code = await browser.CodeAsync(Totp.Code(SeededKey, stepOffset: 1));
        Assert.Equal(HttpStatusCode.OK, code.StatusCode);
        var session = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/session");
        Assert.True(session.GetProperty("signedIn").GetBoolean());
        Assert.Equal("quinn", session.GetProperty("username").GetString());
        await browser.PostAsync("/api/v1/account/sign-out", new { });
        session = await browser.Http.GetFromJsonAsync<JsonElement>("/api/v1/account/session");
        Assert.False(session.GetProperty("signedIn").GetBoolean());
    }

    [Fact]
    [Trait("Requirement", "IDN-003")]
    public async Task The_authenticator_key_is_stored_encrypted_and_recovery_codes_only_as_hashes()
    {
        var (_, key, id) = await NewUserAsync();
        string recovery;
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
            recovery = (await users.GenerateNewTwoFactorRecoveryCodesAsync((await users.FindByIdAsync(id.ToString()))!, 10))!.First();
        }
        var stored = await QueryAsync(fx.SuperuserConnection,
            "SELECT name, value FROM idp.user_token WHERE user_id = @id", r => (r.GetString(0), r.GetString(1)), ("id", id));
        var authenticator = stored.Single(t => t.Item1 == "AuthenticatorKey").Item2;
        Assert.DoesNotContain(IdentityStartup.Base32(key), authenticator, StringComparison.Ordinal);
        var codes = stored.Single(t => t.Item1 == "RecoveryCodes").Item2;
        Assert.DoesNotContain(recovery.Replace("-", "", StringComparison.Ordinal), codes.Replace("-", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AccountUserStore.HashRecoveryCode(recovery), codes, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Requirement", "IDN-008")]
    [Trait("Requirement", "IDN-007")]
    public async Task The_identity_schema_is_isolated_and_its_security_log_is_append_only()
    {
        foreach (var tenantRole in new[] { fx.AppConnection, fx.PlatformConnection, fx.ControlConnection })
        {
            var denied = await Assert.ThrowsAsync<PostgresException>(() => QueryAsync(tenantRole, "SELECT count(*) FROM idp.\"user\"", r => r.GetInt64(0)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        }
        var noTenantData = await Assert.ThrowsAsync<PostgresException>(() => QueryAsync(fx.IdentityConnection, "SELECT count(*) FROM ti.tenant", r => r.GetInt64(0)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, noTenantData.SqlState);
        var noControlPlane = await Assert.ThrowsAsync<PostgresException>(() => QueryAsync(fx.IdentityConnection, "SELECT count(*) FROM cp.billing_account", r => r.GetInt64(0)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, noControlPlane.SqlState);
        foreach (var change in new[] { "UPDATE idp.security_event SET reason = 'x'", "DELETE FROM idp.security_event" })
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => QueryAsync(fx.IdentityConnection, change, r => r.GetInt64(0)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    [Trait("Requirement", "NFR-MIGRATIONS")]
    [Trait("Requirement", "IDN-008")]
    public async Task Every_identity_entity_reads_from_its_table()
    {
        // The SQL migration and the EF model must not drift: a missing or renamed column fails here.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDb>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var set = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!.MakeGenericMethod(entity.ClrType).Invoke(db, null)!;
            var query = (IQueryable<object>)set;
            await query.Take(1).ToListAsync();
        }
    }

    private const string Password = "a-long-test-password-for-identity";

    /// <summary>A fresh confirmed account with its own authenticator key, so tests never share lockout or code-reuse state.</summary>
    private async Task<(string UserName, byte[] Key, Guid Id)> NewUserAsync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AccountUser>>();
        var store = (IUserAuthenticatorKeyStore<AccountUser>)scope.ServiceProvider.GetRequiredService<IUserStore<AccountUser>>();
        var userName = "idn-" + Guid.NewGuid().ToString("N")[..12];
        var user = new AccountUser
        {
            Id = Guid.CreateVersion7(),
            UserName = userName,
            Email = $"{userName}@example.invalid",
            EmailConfirmed = true,
            DisplayName = "Identity Test",
            CreatedAt = DateTimeOffset.UtcNow,
            LockoutEnabled = true,
        };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        var key = RandomNumberGenerator.GetBytes(20);
        await store.SetAuthenticatorKeyAsync(user, IdentityStartup.Base32(key), CancellationToken.None);
        Assert.True((await users.UpdateAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return (userName, key, user.Id);
    }

    private async Task<List<string>> EventTypesAsync(Guid userId) =>
        await QueryAsync(fx.SuperuserConnection, "SELECT event_type FROM idp.security_event WHERE user_id = @id", r => r.GetString(0), ("id", userId));

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static IEnumerable<string?> Audiences(JsonElement claims) =>
        claims.GetProperty("aud") is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(x => x.GetString()) : [claims.GetProperty("aud").GetString()];

    private static async Task<List<T>> QueryAsync<T>(string connection, string sql, Func<NpgsqlDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync())
            rows.Add(read(reader));
        return rows;
    }
}
