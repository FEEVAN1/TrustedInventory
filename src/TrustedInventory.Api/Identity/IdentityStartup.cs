using System.Text;
using Microsoft.AspNetCore.Identity;
using OpenIddict.Abstractions;
using TrustedInventory.Infrastructure.Identity;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace TrustedInventory.Api.Identity;

/// <summary>A web client allowed to sign people in (configuration <c>Identity:Clients</c>).</summary>
public sealed class IdentityClientOptions
{
    public string ClientId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string[] RedirectUris { get; set; } = [];
    public string[] PostLogoutRedirectUris { get; set; } = [];
}

/// <summary>
/// Runs once at startup (DEC-114): registers the configured public clients with OpenIddict (code flow with PKCE only) and, in
/// Development and Testing only, makes sure the six SYNTHETIC users exist with their fixed subjects (AGT-004).
/// </summary>
public sealed class IdentityStartup(IServiceProvider services, IConfiguration config, IHostEnvironment environment) : IHostedService
{
    /// <summary>
    /// The synthetic users the seed data and tests already know, with the subjects their memberships use. The test users get the shared
    /// authenticator seed, so automated tests can compute their codes; the Super Admin is the account a person uses by hand, so it starts
    /// with no authenticator and sets one up (QR code and recovery codes) on its first sign-in, like every real account (DEC-119).
    /// </summary>
    public static readonly IReadOnlyList<(Guid Id, string UserName, string DisplayName, bool SharedAuthenticator)> SyntheticUsers =
    [
        (Guid.Parse("00000000-0000-4000-8000-000000000001"), "platform-admin", "Platform Admin", true),
        (Guid.Parse("00000000-0000-4000-8000-000000000002"), "alice", "Alice Synthetic", true),
        (Guid.Parse("00000000-0000-4000-8000-000000000003"), "quinn", "Quinn Synthetic", true),
        (Guid.Parse("00000000-0000-4000-8000-000000000004"), "bob", "Bob Synthetic", true),
        (Guid.Parse("00000000-0000-4000-8000-000000000005"), "billing-operator", "Billing Operator", true),
        (Guid.Parse("00000000-0000-4000-8000-000000000006"), "super-admin", "Super Admin", false),
    ];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        await RegisterClientsAsync(scope.ServiceProvider, cancellationToken);
        await SeedSyntheticUsersAsync(scope.ServiceProvider, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task RegisterClientsAsync(IServiceProvider sp, CancellationToken ct)
    {
        var manager = sp.GetRequiredService<IOpenIddictApplicationManager>();
        foreach (var client in config.GetSection("Identity:Clients").Get<IdentityClientOptions[]>() ?? [])
        {
            var descriptor = new OpenIddictApplicationDescriptor
            {
                ClientId = client.ClientId,
                DisplayName = client.DisplayName,
                ClientType = ClientTypes.Public,
                ApplicationType = ApplicationTypes.Web,
                ConsentType = ConsentTypes.Implicit,
                Permissions =
                {
                    Permissions.Endpoints.Authorization,
                    Permissions.Endpoints.Token,
                    Permissions.Endpoints.EndSession,
                    Permissions.GrantTypes.AuthorizationCode,
                    Permissions.ResponseTypes.Code,
                    Permissions.Scopes.Profile,
                    Permissions.Scopes.Email,
                },
                Requirements = { Requirements.Features.ProofKeyForCodeExchange },
            };
            foreach (var uri in client.RedirectUris)
                descriptor.RedirectUris.Add(new Uri(uri, UriKind.Absolute));
            foreach (var uri in client.PostLogoutRedirectUris)
                descriptor.PostLogoutRedirectUris.Add(new Uri(uri, UriKind.Absolute));

            if (await manager.FindByClientIdAsync(client.ClientId, ct) is { } existing)
                await manager.UpdateAsync(existing, descriptor, ct);
            else
                await manager.CreateAsync(descriptor, ct);
        }
    }

    private async Task SeedSyntheticUsersAsync(IServiceProvider sp, CancellationToken ct)
    {
        var password = config["Identity:SyntheticUsers:Password"];
        var otpSecret = config["Identity:SyntheticUsers:OtpSecret"];
        if (string.IsNullOrEmpty(password) && string.IsNullOrEmpty(otpSecret))
            return;
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
            throw new InvalidOperationException("Identity:SyntheticUsers is for Development and Testing only (AGT-004).");
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(otpSecret))
            throw new InvalidOperationException("Identity:SyntheticUsers needs both Password and OtpSecret.");

        var users = sp.GetRequiredService<UserManager<AccountUser>>();
        var store = (IUserAuthenticatorKeyStore<AccountUser>)sp.GetRequiredService<IUserStore<AccountUser>>();
        var clock = sp.GetRequiredService<TimeProvider>();
        // The authenticator key is the base32 form of the seed's UTF-8 bytes, so the codes the browser tests compute from
        // TI_DEV_OTP_SECRET (web/e2e/support.ts totp) are the codes Identity expects.
        var authenticatorKey = Base32(Encoding.UTF8.GetBytes(otpSecret));
        foreach (var (id, userName, displayName, sharedAuthenticator) in SyntheticUsers)
        {
            if (await users.FindByIdAsync(id.ToString()) is not null)
                continue;
            var user = new AccountUser
            {
                Id = id,
                UserName = userName,
                Email = $"{userName}@example.invalid",
                EmailConfirmed = true,
                DisplayName = displayName,
                CreatedAt = clock.GetUtcNow(),
                LockoutEnabled = true,
            };
            Check(await users.CreateAsync(user, password), userName);
            if (!sharedAuthenticator)
                continue;
            // UserManager only offers a random new key; the store takes the given one, and UpdateAsync saves it.
            await store.SetAuthenticatorKeyAsync(user, authenticatorKey, ct);
            Check(await users.UpdateAsync(user), userName);
            Check(await users.SetTwoFactorEnabledAsync(user, true), userName);
        }
        ct.ThrowIfCancellationRequested();
    }

    private static void Check(IdentityResult result, string userName)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException($"Seeding synthetic user {userName} failed: {string.Join("; ", result.Errors.Select(e => e.Code))}");
    }

    /// <summary>RFC 4648 base32 without padding, the form authenticator apps and Identity read.</summary>
    public static string Base32(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }
}
