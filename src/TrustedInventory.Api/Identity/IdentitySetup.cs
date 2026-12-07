using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using TrustedInventory.Infrastructure;
using TrustedInventory.Infrastructure.Identity;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace TrustedInventory.Api.Identity;

/// <summary>
/// The platform's own identity (DEC-114): ASP.NET Core Identity for accounts and second factors, OpenIddict as the OIDC authorization
/// server, both on the <c>idp</c> schema through the <c>ti_identity</c> login. The API keeps validating bearer tokens with JwtBearer;
/// this adds the in-house issuer and its public key to the accepted ones, next to the development provider until DEC-114 stage 6.
/// </summary>
public static class IdentitySetup
{
    public const string ApiResource = "trustedinventory-api";

    public static IServiceCollection AddInHouseIdentity(this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        var connection = DependencyInjection.Required(config, "ConnectionStrings:Identity");
        DependencyInjection.Required(config, "Identity:LoginUrl");
        DependencyInjection.Required(config, "Identity:WebAppUrl");
        var mail = config.GetSection("Identity:Mail").Get<IdentityMailOptions>() ?? new IdentityMailOptions();
        mail.FromAddress = DependencyInjection.Required(config, "Identity:Mail:FromAddress");
        services.AddSingleton(mail);
        // SMTP by default (Mailpit, or Resend's relay); Resend's HTTPS API where the host blocks outbound SMTP (Railway, DEC-124).
        switch (mail.Transport)
        {
            case "smtp":
                mail.Host = DependencyInjection.Required(config, "Identity:Mail:Host");
                services.AddSingleton<IIdentityMailTransport, SmtpIdentityMailTransport>();
                break;
            case "resend-api":
                DependencyInjection.Required(config, "Identity:Mail:ApiKey");
                services.AddHttpClient<IIdentityMailTransport, ResendApiMailTransport>(c =>
                {
                    c.BaseAddress = new Uri(mail.ApiUrl, UriKind.Absolute);
                    c.Timeout = TimeSpan.FromSeconds(30);
                });
                break;
            default:
                throw new InvalidOperationException($"Identity:Mail:Transport must be 'smtp' or 'resend-api', not '{mail.Transport}'.");
        }
        services.AddScoped<IdentityMailOutbox>();
        services.AddSingleton<IdentityMailer>();
        services.AddHostedService(sp => sp.GetRequiredService<IdentityMailer>());
        var keys = IdentityKeys.Load(config);
        services.AddSingleton(keys);

        // One connection pool for the host (a singleton the container disposes), shared by every IdentityDb instance. Building the
        // data source inside the options callback would open a new pool per request.
        services.AddSingleton(_ => new IdentityDataSource(Npgsql.NpgsqlDataSource.Create(connection)));
        services.AddDbContext<IdentityDb>((sp, o) =>
        {
            o.UseNpgsql(sp.GetRequiredService<IdentityDataSource>().Source);
            o.UseOpenIddict<Guid>();
        });
        services.AddScoped<SecurityEventLog>();

        // Key ring in the database (cookies, link tokens, authenticator key encryption).
        services.AddDataProtection().SetApplicationName("TrustedInventory");
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>>(sp => new ConfigureOptions<KeyManagementOptions>(o =>
            o.XmlRepository = new IdentityXmlRepository(sp.GetRequiredService<IServiceScopeFactory>())));

        services.AddIdentityCore<AccountUser>(o =>
            {
                // IDN-004: length, not composition; the username and email are refused by AccountPasswordValidator.
                o.Password.RequiredLength = 12;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequiredUniqueChars = 1;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
                o.User.RequireUniqueEmail = true;
                o.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyz0123456789._-";
                o.SignIn.RequireConfirmedEmail = true;
                o.Tokens.AuthenticatorIssuer = "TrustedInventory";
                o.Tokens.EmailConfirmationTokenProvider = EmailConfirmationTokenProvider.ProviderName;
            })
            .AddUserStore<AccountUserStore>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<EmailConfirmationTokenProvider>(EmailConfirmationTokenProvider.ProviderName)
            .AddPasswordValidator<AccountPasswordValidator>();

        // Emailed links: password reset for one hour (IDN-005), email confirmation for 24 hours (IDN-002). Both are Data Protection
        // tokens bound to the account's security stamp, so a reset or a changed password voids earlier links.
        services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(1));
        services.Configure<EmailConfirmationTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(24));

        // The sign-in cookie: only on the API's own identity routes, never a bearer substitute.
        var strictTransport = !environment.IsDevelopment() && !environment.IsEnvironment("Testing");
        services.AddAuthentication().AddCookie(SignInSession.Scheme, o =>
        {
            o.Cookie.Name = SignInSession.CookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = strictTransport ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.SlidingExpiration = false;
            o.ExpireTimeSpan = SignInSession.CompleteLifetime;
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });

        services.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDb>().ReplaceDefaultEntities<Guid>())
            .AddServer(o =>
            {
                o.SetIssuer(keys.Issuer);
                o.SetAuthorizationEndpointUris("connect/authorize")
                    .SetTokenEndpointUris("connect/token")
                    .SetEndSessionEndpointUris("connect/endsession");
                o.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
                // S256 only: "plain" would send the verifier itself as the challenge (SEC-INPUT, DEC-114).
                o.Configure(options => options.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));
                o.RegisterScopes(Scopes.OpenId, Scopes.Profile, Scopes.Email);
                // Same lifetimes the API was built for (5-minute access tokens); codes are single-use and short.
                o.SetAccessTokenLifetime(TimeSpan.FromMinutes(5));
                o.SetIdentityTokenLifetime(TimeSpan.FromMinutes(5));
                o.SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(2));
                o.AddSigningKey(keys.Signing);
                o.AddEncryptionKey(keys.Encryption);
                // The API validates access tokens itself (JwtBearer), so they are signed JWTs, not encrypted ones.
                o.DisableAccessTokenEncryption();
                var aspNet = o.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableEndSessionEndpointPassthrough();
                if (!strictTransport)
                    aspNet.DisableTransportSecurityRequirement(); // http://localhost in Development and Testing only
            });

        services.AddHostedService<IdentityStartup>();

        // Bearer tokens come from this issuer only (DEC-114 stage 6): its issuer and public key, given in process as static
        // configuration, so the API never fetches its own discovery document. Registered after AddApiAuthentication, whose options
        // callback creates the validation parameters this fills in.
        services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
        {
            o.Configuration = new OpenIdConnectConfiguration { Issuer = keys.Issuer.AbsoluteUri };
            o.Configuration.SigningKeys.Add(keys.PublicSigning);
            o.TokenValidationParameters.ValidIssuer = keys.Issuer.AbsoluteUri;
            o.TokenValidationParameters.IssuerSigningKey = keys.PublicSigning;
        });
        return services;
    }
}

/// <summary>The <c>ti_identity</c> connection pool (DEC-114), disposed with the host.</summary>
public sealed class IdentityDataSource(Npgsql.NpgsqlDataSource source) : IDisposable
{
    public Npgsql.NpgsqlDataSource Source { get; } = source;

    public void Dispose() => Source.Dispose();
}

/// <summary>Email confirmation links: their own Data Protection purpose and a 24-hour lifetime (IDN-002).</summary>
public sealed class EmailConfirmationTokenProviderOptions : DataProtectionTokenProviderOptions
{
    public EmailConfirmationTokenProviderOptions()
    {
        Name = EmailConfirmationTokenProvider.ProviderName;
        TokenLifespan = TimeSpan.FromHours(24);
    }
}

public sealed class EmailConfirmationTokenProvider(IDataProtectionProvider dataProtection, IOptions<EmailConfirmationTokenProviderOptions> options,
    ILogger<DataProtectorTokenProvider<AccountUser>> logger) : DataProtectorTokenProvider<AccountUser>(dataProtection, options, logger)
{
    public const string ProviderName = "EmailConfirmation";
}
