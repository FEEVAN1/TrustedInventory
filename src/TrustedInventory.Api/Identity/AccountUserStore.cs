using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

/// <summary>
/// ASP.NET Core Identity's user store with two secrets kept safer than its defaults (IDN-003): the authenticator key is encrypted with
/// Data Protection before it is stored, and recovery codes are stored only as SHA-256 hashes (Identity keeps both as plain text).
/// </summary>
public sealed class AccountUserStore(IdentityDb db, IDataProtectionProvider dataProtection, IdentityErrorDescriber? describer = null)
    : UserOnlyStore<AccountUser, IdentityDb, Guid>(db, describer)
{
    private readonly IDataProtector _keys = dataProtection.CreateProtector("TrustedInventory.Identity.AuthenticatorKey.v1");

    public override Task SetAuthenticatorKeyAsync(AccountUser user, string key, CancellationToken cancellationToken) =>
        base.SetAuthenticatorKeyAsync(user, _keys.Protect(key), cancellationToken);

    public override async Task<string?> GetAuthenticatorKeyAsync(AccountUser user, CancellationToken cancellationToken)
    {
        var stored = await base.GetAuthenticatorKeyAsync(user, cancellationToken);
        return stored is null ? null : _keys.Unprotect(stored);
    }

    public override Task ReplaceCodesAsync(AccountUser user, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken) =>
        base.ReplaceCodesAsync(user, recoveryCodes.Select(HashRecoveryCode), cancellationToken);

    public override Task<bool> RedeemCodeAsync(AccountUser user, string code, CancellationToken cancellationToken) =>
        base.RedeemCodeAsync(user, HashRecoveryCode(code), cancellationToken);

    /// <summary>Case and the hyphen do not matter when a code is typed: "abcde-12345", "ABCDE12345" are the same code.</summary>
    public static string HashRecoveryCode(string code)
    {
        var normalized = new string(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}
