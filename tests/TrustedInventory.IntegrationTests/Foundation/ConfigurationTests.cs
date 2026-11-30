using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Foundation;

/// <summary>The API fails closed on missing security settings instead of starting with defaults (NFR-CONFIG, SEC-TRANSPORT).</summary>
[Collection(ApiTestGroup.Name)]
public sealed class ConfigurationTests(ApiFixture fx)
{
    [Theory]
    [Trait("Requirement", "NFR-CONFIG")]
    [InlineData("ConnectionStrings:App")]
    [InlineData("ConnectionStrings:Platform")]
    [InlineData("ConnectionStrings:Control")]
    [InlineData("Paging:CursorKey")]
    [InlineData("Auth:Audience")]
    [InlineData("ConnectionStrings:Identity")]
    [InlineData("Identity:Issuer")]
    [InlineData("Identity:SigningKey")]
    [InlineData("Identity:EncryptionKey")]
    [InlineData("Identity:LoginUrl")]
    [InlineData("Identity:WebAppUrl")]
    [InlineData("Identity:Mail:Host")]
    [InlineData("Identity:Mail:FromAddress")]
    public void Startup_refuses_to_run_without_a_required_setting(string key)
    {
        using var factory = fx.Factory.WithWebHostBuilder(web => web.UseSetting(key, ""));
        var refused = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        var messages = string.Join(" | ", Chain(refused).Select(e => e.Message));
        Assert.Contains($"Configuration value '{key}' is required.", messages, StringComparison.Ordinal);
    }

    /// <summary>
    /// DEC-114 stage 6: the platform's own issuer is the only one. Its address and key are configured in process, so no discovery
    /// document is fetched; a token signed with the right key but naming another issuer is refused.
    /// </summary>
    [Fact]
    [Trait("Requirement", "NFR-CONFIG")]
    [Trait("Requirement", "IAM-002")]
    [Trait("Requirement", "IDN-001")]
    public async Task Bearer_tokens_are_accepted_only_from_the_in_house_issuer()
    {
        var options = fx.Factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>().Get(JwtBearerDefaults.AuthenticationScheme);
        Assert.Equal(ApiFixture.IdentityIssuer, options.TokenValidationParameters.ValidIssuer);
        Assert.Null(options.TokenValidationParameters.ValidIssuers);
        Assert.Null(options.Authority);
        Assert.True(string.IsNullOrEmpty(options.MetadataAddress));
        Assert.Equal(ApiFixture.IdentityIssuer, options.Configuration!.Issuer);

        var client = fx.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Issue(SeedData.PlatformAdmin, issuer: "https://another-issuer.test.trustedinventory.invalid/"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Issue(SeedData.PlatformAdmin));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/me")).StatusCode);
    }

    private static IEnumerable<Exception> Chain(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
            yield return x;
        if (e is AggregateException a)
            foreach (var inner in a.InnerExceptions.SelectMany(Chain))
                yield return inner;
    }
}
