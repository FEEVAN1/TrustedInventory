using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;

namespace TrustedInventory.IntegrationTests.Support;

/// <summary>
/// A browser against the in-house issuer (DEC-114): keeps the sign-in cookie, does not follow redirects, and walks the sign-in steps and
/// the authorization code flow with PKCE the way the web app will.
/// </summary>
public sealed class IdentityBrowser
{
    public IdentityBrowser(ApiFixture fx)
    {
        Http = fx.Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri(ApiFixture.IdentityIssuer),
        });
    }

    public HttpClient Http { get; }

    public Task<HttpResponseMessage> PostAsync(string path, object body, string? origin = null, bool browserHeader = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (browserHeader)
            request.Headers.Add("X-Requested-With", "TrustedInventory");
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        return Http.SendAsync(request);
    }

    public Task<HttpResponseMessage> PasswordAsync(string login, string password) =>
        PostAsync("/api/v1/account/sign-in", new { login, password });

    public Task<HttpResponseMessage> CodeAsync(string code) =>
        PostAsync("/api/v1/account/sign-in/second-factor", new { code });

    /// <summary>Password then a current code from <paramref name="authenticatorKey"/>; asserts both steps succeed.</summary>
    public async Task SignInAsync(string login, string password, byte[] authenticatorKey)
    {
        var first = await PasswordAsync(login, password);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("SecondFactor", await StepAsync(first));
        var second = await CodeAsync(Totp.Code(authenticatorKey));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("Complete", await StepAsync(second));
    }

    public static async Task<string?> StepAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("step").GetString();

    public sealed record Pkce(string Verifier, string Challenge)
    {
        public static Pkce Create()
        {
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            return new Pkce(verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
        }
    }

    public static string AuthorizeUrl(Pkce pkce, string redirectUri = ApiFixture.WebRedirectUri, IDictionary<string, string?>? extra = null)
    {
        var query = new Dictionary<string, string?>
        {
            ["client_id"] = ApiFixture.WebClientId,
            ["response_type"] = "code",
            ["scope"] = "openid profile email",
            ["redirect_uri"] = redirectUri,
            ["code_challenge"] = pkce.Challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = "state-123",
        };
        foreach (var (k, v) in extra ?? new Dictionary<string, string?>())
            query[k] = v;
        return QueryHelpers.AddQueryString("/connect/authorize", query);
    }

    /// <summary>The authorization code from a redirect to the client, or null when the issuer sent the browser elsewhere.</summary>
    public async Task<string?> AuthorizeAsync(Pkce pkce, IDictionary<string, string?>? extra = null)
    {
        var response = await Http.GetAsync(AuthorizeUrl(pkce, extra: extra));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var location = response.Headers.Location!;
        if (!location.AbsoluteUri.StartsWith(ApiFixture.WebRedirectUri, StringComparison.Ordinal))
            return null;
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("state-123", query["state"].ToString());
        return query["code"].ToString();
    }

    public async Task<HttpResponseMessage> TokenResponseAsync(string code, string verifier) =>
        await Http.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = ApiFixture.WebRedirectUri,
            ["client_id"] = ApiFixture.WebClientId,
            ["code_verifier"] = verifier,
        }));

    /// <summary>Signs in already, then runs the code flow: (access token, ID token).</summary>
    public async Task<(string AccessToken, string IdToken)> TokensAsync()
    {
        var pkce = Pkce.Create();
        var code = await AuthorizeAsync(pkce) ?? throw new InvalidOperationException("No authorization code: not signed in.");
        var response = await TokenResponseAsync(code, pkce.Verifier);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("access_token").GetString()!, body.GetProperty("id_token").GetString()!);
    }

    public static JsonElement Claims(string jwt)
    {
        var payload = jwt.Split('.')[1];
        return JsonDocument.Parse(Base64UrlDecode(payload)).RootElement;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}

/// <summary>RFC 6238 TOTP (SHA-1, 30 s, 6 digits), as an authenticator app computes it; test-side only.</summary>
public static class Totp
{
    public static string Code(byte[] key, DateTimeOffset? at = null, int stepOffset = 0)
    {
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30 + stepOffset;
        var message = new byte[8];
        for (var i = 7; i >= 0; i--, counter >>= 8)
            message[i] = (byte)(counter & 0xff);
        // CA5350: RFC 6238 TOTP is defined on HMAC-SHA1 and authenticator apps compute exactly that; this mirrors them, test-side only.
#pragma warning disable CA5350
        var hash = HMACSHA1.HashData(key, message);
#pragma warning restore CA5350
        var offset = hash[^1] & 0xf;
        var value = ((hash[offset] & 0x7f) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static byte[] FromBase32(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var output = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in base32.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xff));
                bits -= 8;
            }
        }
        return output.ToArray();
    }
}
