using Microsoft.AspNetCore.Identity;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

/// <summary>
/// Password rule beyond length (IDN-004, the policy the Keycloak realm had): not the username and not the email address, compared
/// without regard to case. Length (12) is Identity's own option; no composition rules, as current guidance advises.
/// </summary>
public sealed class AccountPasswordValidator : IPasswordValidator<AccountUser>
{
    public Task<IdentityResult> ValidateAsync(UserManager<AccountUser> manager, AccountUser user, string? password)
    {
        if (password is null)
            return Task.FromResult(IdentityResult.Failed(new IdentityError { Code = "PasswordRequired", Description = "Enter a password." }));
        bool Same(string? value) => value is { Length: > 0 } && string.Equals(password, value, StringComparison.OrdinalIgnoreCase);
        if (Same(user.UserName) || Same(user.Email))
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordMatchesAccount",
                Description = "The password must not be your username or email address.",
            }));
        return Task.FromResult(IdentityResult.Success);
    }
}
