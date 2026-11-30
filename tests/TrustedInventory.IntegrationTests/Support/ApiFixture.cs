using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;
using Testcontainers.PostgreSql;
using TrustedInventory.Migrator;

namespace TrustedInventory.IntegrationTests.Support;

/// <summary>
/// Real PostgreSQL 16 (section 19: in-memory providers are not evidence), bootstrapped and migrated with the
/// production migrator, plus the API hosted in-process with the test token issuer.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private const string AppPassword = "test-app-password";
    private const string PlatformPassword = "test-platform-password";
    private const string MigratorPassword = "test-migrator-password";
    private const string ControlPassword = "test-control-password";
    private const string IdentityPassword = "test-identity-password";

    /// <summary>In-house issuer of this host (DEC-114): the test server's own address, as a browser would see it.</summary>
    public const string IdentityIssuer = "http://localhost/";
    public const string LoginUrl = "http://localhost:5173/login";
    public const string WebAppUrl = "http://localhost:5173";

    /// <summary>Identity emails recorded instead of sent (DEC-114 stage 3).</summary>
    public CapturingMailTransport Mail { get; } = new();
    public const string WebClientId = "trustedinventory-pwa";
    public const string WebRedirectUri = "http://localhost:5173/callback";
    public const string ReauthRedirectUri = "http://localhost:5173/reauth.html";

    /// <summary>SYNTHETIC password and authenticator seed of the seeded users (alice, quinn, bob, platform-admin, billing-operator).</summary>
    public const string SyntheticPassword = "test-synthetic-user-password";
    public const string SyntheticOtpSecret = "test-synthetic-otp-seed-0123456789";
    public const string SyntheticPlatformAdmin = "00000000-0000-4000-8000-000000000001";

    private static readonly byte[] IdentitySigningKey = RSA.Create(2048).ExportPkcs8PrivateKey();


    /// <summary>Synthetic simulator webhook secret (DEC-064); never a real provider secret.</summary>
    public const string SimulatorSecret = "test-simulator-signing-secret-0123456789";

    public static readonly byte[] InboxKey = new byte[32].Select((_, i) => (byte)(i + 51)).ToArray();

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16")
        .WithDatabase("trustedinventory")
        .Build();

    private WebApplicationFactory<Program>? _factory;

    public string SuperuserConnection => _db.GetConnectionString();
    public string AppConnection => Connection("ti_app", AppPassword);
    public string PlatformConnection => Connection("ti_platform", PlatformPassword);
    public string MigratorConnection => Connection("ti_migrator", MigratorPassword);
    public string ControlConnection => Connection("ti_control", ControlPassword);
    public string IdentityConnection => Connection("ti_identity", IdentityPassword);

    public WebApplicationFactory<Program> Factory => _factory ?? throw new InvalidOperationException("Fixture not started.");

    public SeedData Seed { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        await ClusterBootstrap.ApplyAsync(SuperuserConnection, new Dictionary<string, string>
        {
            ["ti_migrator"] = MigratorPassword,
            ["ti_app"] = AppPassword,
            ["ti_platform"] = PlatformPassword,
            ["ti_control"] = ControlPassword,
            ["ti_identity"] = IdentityPassword,
        }, TextWriter.Null);
        await new MigrationRunner(MigratorConnection, TextWriter.Null).ApplyAsync();
        Seed = await SeedData.CreateAsync(SuperuserConnection);

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Testing");
            web.UseSetting("ConnectionStrings:App", AppConnection);
            web.UseSetting("ConnectionStrings:Platform", PlatformConnection);
            web.UseSetting("ConnectionStrings:Control", ControlConnection);
            web.UseSetting("ConnectionStrings:Identity", IdentityConnection);
            web.UseSetting("Identity:Issuer", IdentityIssuer);
            web.UseSetting("Identity:SigningKey", Convert.ToBase64String(IdentitySigningKey));
            web.UseSetting("Identity:EncryptionKey", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 151)).ToArray()));
            web.UseSetting("Identity:LoginUrl", LoginUrl);
            web.UseSetting("Identity:WebAppUrl", WebAppUrl);
            web.UseSetting("Identity:Mail:Host", "smtp.test.invalid");
            web.UseSetting("Identity:Mail:FromAddress", "no-reply@example.invalid");
            web.UseSetting("Identity:Mail:PollSeconds", "3600"); // tests send the outbox themselves
            web.UseSetting("Identity:Clients:0:ClientId", WebClientId);
            web.UseSetting("Identity:Clients:0:DisplayName", "TrustedInventory web app (test)");
            web.UseSetting("Identity:Clients:0:RedirectUris:0", WebRedirectUri);
            web.UseSetting("Identity:Clients:0:RedirectUris:1", ReauthRedirectUri);
            web.UseSetting("Identity:Clients:0:PostLogoutRedirectUris:0", "http://localhost:5173/");
            web.UseSetting("Identity:SyntheticUsers:Password", SyntheticPassword);
            web.UseSetting("Identity:SyntheticUsers:OtpSecret", SyntheticOtpSecret);
            web.UseSetting("Cors:AllowedOrigins:0", "http://localhost:5173");
            web.UseSetting("RateLimit:AccountPerMinute", "100000");
            web.UseSetting("Platform:BillingSubjects:0", SeedData.PlatformBilling);
            web.UseSetting("Billing:Simulator:SigningSecret", SimulatorSecret);
            web.UseSetting("Billing:InboxKey", Convert.ToBase64String(InboxKey));
            web.UseSetting("Paging:CursorKey", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()));
            web.UseSetting("Invitations:TokenKey", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 101)).ToArray()));
            web.UseSetting("Auth:Authority", TestTokens.Issuer);
            web.UseSetting("Auth:Audience", TestTokens.Audience);
            // As in the Compose stack: re-authentication ID tokens are addressed to the web client (DEC-086, DEC-114).
            web.UseSetting("Auth:ReauthAudiences:0", TestTokens.Audience);
            web.UseSetting("Auth:ReauthAudiences:1", WebClientId);
            web.UseSetting("Platform:AdministratorSubjects:0", SeedData.PlatformAdmin);
            // The seeded SYNTHETIC platform-admin account of the in-house identity (DEC-114), whose subject is a GUID like every real one.
            web.UseSetting("Platform:AdministratorSubjects:1", SyntheticPlatformAdmin);
            web.UseSetting("RateLimit:PermitsPerMinute", "100000");
            web.UseSetting("RateLimit:HumanPerMinute", "100000");
            web.UseSetting("RateLimit:ServicePerMinute", "100000");
            web.UseSetting("RateLimit:PerIdentityPerMinute", "100000");
            web.UseSetting("Storage:Directory", Path.Combine(Path.GetTempPath(), "ti-objects-simulated-" + Guid.NewGuid().ToString("N")));
            web.UseSetting("Storage:LinkKey", Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 201)).ToArray()));
            web.ConfigureServices(services =>
            {
                services.AddSingleton<TrustedInventory.Api.Identity.IIdentityMailTransport>(Mail);
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
                {
                    // Static metadata instead of discovery; every other validation rule stays as in production.
                    o.Configuration = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                    o.Configuration.SigningKeys.Add(TestTokens.SigningKey);
                    o.TokenValidationParameters.IssuerSigningKey = TestTokens.SigningKey;
                });
            });
        });
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        await _db.DisposeAsync();
    }

    /// <summary>HTTP client acting as <paramref name="subject"/> in <paramref name="tenantId"/> (null: no tenant header).</summary>
    public HttpClient Client(string subject, Guid? tenantId, bool mfa = true)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Issue(subject, mfa));
        if (tenantId is { } t)
            client.DefaultRequestHeaders.Add("X-Tenant-Id", t.ToString());
        return client;
    }

    public HttpClient Anonymous() => Factory.CreateClient();

    /// <summary>Backup of the whole database with pg_dump inside the container (AT-LFC-02, AT-OPS-01 drills on throwaway data).</summary>
    public async Task BackupAsync(string name)
    {
        var result = await _db.ExecAsync(["pg_dump", "-U", "postgres", "-d", "trustedinventory", "-Fc", "-f", $"/tmp/{name}.dump"]);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"pg_dump failed: {result.Stderr}");
    }

    /// <summary>Restores a backup into a new database in the same cluster (same roles); returns its connection string for <paramref name="user"/>.</summary>
    public async Task<string> RestoreAsync(string name, string database, string user, string password)
    {
        var create = await _db.ExecAsync(["createdb", "-U", "postgres", database]);
        if (create.ExitCode != 0)
            throw new InvalidOperationException($"createdb failed: {create.Stderr}");
        var restore = await _db.ExecAsync(["pg_restore", "-U", "postgres", "-d", database, "--exit-on-error", $"/tmp/{name}.dump"]);
        if (restore.ExitCode != 0)
            throw new InvalidOperationException($"pg_restore failed: {restore.Stderr}");
        return new NpgsqlConnectionStringBuilder(SuperuserConnection) { Database = database, Username = user, Password = password }.ConnectionString;
    }

    public const string ControlRolePassword = ControlPassword;
    public const string AppRolePassword = AppPassword;
    public const string PlatformRolePassword = PlatformPassword;

    private string Connection(string user, string password) =>
        new NpgsqlConnectionStringBuilder(SuperuserConnection) { Username = user, Password = password }.ConnectionString;
}

[CollectionDefinition(Name)]
public sealed class ApiTestGroup : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
