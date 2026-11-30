using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

/// <summary>Next step of a sign-in (contract <c>SignInStep</c>). Tokens are issued only after <see cref="Complete"/>.</summary>
public enum SignInStep { SignIn, VerifyEmail, EnrolAuthenticator, SecondFactor, Complete }

/// <summary>
/// The <c>ti_signin</c> cookie (DEC-114, contract <c>signInCookie</c>): HttpOnly, SameSite=Strict, Data Protection encrypted. It
/// carries one sign-in through its steps and, once complete, lets the authorization endpoint issue codes without asking again until
/// it expires or the account's security stamp changes. It is never accepted as a bearer credential on API routes.
/// </summary>
public static class SignInSession
{
    public const string Scheme = "TiSignIn";
    public const string CookieName = "ti_signin";

    /// <summary>A sign-in left half-way expires quickly; a complete one lasts a working day.</summary>
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan CompleteLifetime = TimeSpan.FromHours(8);

    private const string StepClaim = "ti_step";
    private const string StampClaim = "ti_stamp";
    private const string AmrClaim = "amr";
    private const string AuthTimeClaim = "auth_time";

    public sealed record State(Guid UserId, SignInStep Step, IReadOnlyList<string> Amr, DateTimeOffset AuthTime, string? SecurityStamp);

    public static Task IssueAsync(HttpContext http, AccountUser user, SignInStep step, IReadOnlyList<string> amr, DateTimeOffset now)
    {
        var identity = new ClaimsIdentity(Scheme);
        identity.AddClaim(new Claim("sub", user.Id.ToString()));
        identity.AddClaim(new Claim(StepClaim, step.ToString()));
        identity.AddClaim(new Claim(AuthTimeClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        identity.AddClaim(new Claim(StampClaim, user.SecurityStamp ?? ""));
        foreach (var method in amr)
            identity.AddClaim(new Claim(AmrClaim, method));
        var lifetime = step == SignInStep.Complete ? CompleteLifetime : PendingLifetime;
        return http.SignInAsync(Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties
        {
            IsPersistent = false,
            IssuedUtc = now,
            ExpiresUtc = now + lifetime,
            AllowRefresh = false,
        });
    }

    public static async Task<State?> ReadAsync(HttpContext http)
    {
        var result = await http.AuthenticateAsync(Scheme);
        if (!result.Succeeded || result.Principal is not { } p)
            return null;
        if (!Guid.TryParse(p.FindFirst("sub")?.Value, out var userId)
            || !Enum.TryParse<SignInStep>(p.FindFirst(StepClaim)?.Value, out var step)
            || !long.TryParse(p.FindFirst(AuthTimeClaim)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var authTime))
            return null;
        return new State(userId, step, p.FindAll(AmrClaim).Select(c => c.Value).ToList(), DateTimeOffset.FromUnixTimeSeconds(authTime),
            p.FindFirst(StampClaim)?.Value);
    }

    public static Task EndAsync(HttpContext http) => http.SignOutAsync(Scheme);
}
