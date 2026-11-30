using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using TrustedInventory.Application.Common;
using TrustedInventory.Application.Errors;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

public sealed record SignInRequest(string Login, string Password);
public sealed record SecondFactorRequest(string? Code = null, string? RecoveryCode = null);
public sealed record SignInStateResponse(SignInStep Step, string? ReturnTo = null);
public sealed record AccountSessionResponse(bool SignedIn, SignInStep? Step, string? Username, string? DisplayName);

/// <summary>
/// The steps of signing in (DEC-114, contract tag Account): password, then a current authenticator code or one recovery code. The
/// steps are tied to the <c>ti_signin</c> cookie; tokens come only from the authorization endpoint once the sign-in is complete.
/// Wrong usernames, passwords and codes all answer 401 INVALID_CREDENTIALS, so nothing says which part was wrong (IDN-004).
/// </summary>
public static class AccountEndpoints
{
    /// <summary>The header browsers must send (no cross-site form can add it without passing CORS), next to the Origin check.</summary>
    public const string BrowserHeader = "X-Requested-With";
    public const string BrowserHeaderValue = "TrustedInventory";

    /// <summary>An accepted code is refused again for this long, longer than Identity's two-step acceptance window (IDN-003).</summary>
    private static readonly TimeSpan CodeReuseWindow = TimeSpan.FromSeconds(150);

    /// <summary>A real PBKDF2 hash, checked when the account does not exist, so the answer takes as long either way.</summary>
    private static readonly Lazy<string> DummyHash = new(() => new PasswordHasher<AccountUser>().HashPassword(new AccountUser(), "timing-only-not-a-password"));

    public static void MapAccountEndpoints(this IEndpointRouteBuilder api)
    {
        var account = api.MapGroup("/account").AllowAnonymous();
        account.MapPost("/sign-in", SignInAsync).WithName("signIn").Produces<SignInStateResponse>();
        account.MapPost("/sign-in/second-factor", SecondFactorAsync).WithName("verifySecondFactor")
            .Accepts<SecondFactorRequest>("application/json").Produces<SignInStateResponse>();
        account.MapGet("/session", SessionAsync).WithName("getAccountSession").Produces<AccountSessionResponse>();
        account.MapPost("/sign-out", SignOutAsync).WithName("signOut").Produces(StatusCodes.Status204NoContent);
        account.MapAccountRegistration(api); // stage 3: registration, confirmation, authenticator, security summary
        account.MapAccountRecovery(); // stage 4: forgotten password
    }

    private static async Task<IResult> SignInAsync(HttpContext http, SignInRequest body, UserManager<AccountUser> users,
        SecurityEventLog log, TimeProvider clock, IConfiguration config)
    {
        RequireBrowser(http, config);
        if (string.IsNullOrWhiteSpace(body.Login) || body.Login.Length > 254 || string.IsNullOrEmpty(body.Password) || body.Password.Length > 256)
            throw new AppException(ErrorCode.MalformedRequest, "Enter your username or email address and your password.");

        var login = body.Login.Trim();
        var user = login.Contains('@', StringComparison.Ordinal) ? await users.FindByEmailAsync(login) : await users.FindByNameAsync(login);
        if (user is null)
        {
            users.PasswordHasher.VerifyHashedPassword(new AccountUser(), DummyHash.Value, body.Password);
            await log.WriteAsync(SecurityEventTypes.SignInFailed, null);
            throw InvalidCredentials();
        }
        if (await users.IsLockedOutAsync(user))
            throw Locked();
        if (!await users.CheckPasswordAsync(user, body.Password))
        {
            if (await FailAsync(http, users, log, user))
                throw Locked();
            throw InvalidCredentials();
        }

        if (!user.EmailConfirmed)
        {
            await SignInSession.EndAsync(http);
            return Results.Ok(new SignInStateResponse(SignInStep.VerifyEmail));
        }
        var step = user.TwoFactorEnabled ? SignInStep.SecondFactor : SignInStep.EnrolAuthenticator;
        await SignInSession.IssueAsync(http, user, step, ["pwd"], clock.GetUtcNow());
        return Results.Ok(new SignInStateResponse(step));
    }

    private static async Task<IResult> SecondFactorAsync(HttpContext http, UserManager<AccountUser> users, SecurityEventLog log,
        TimeProvider clock, IConfiguration config)
    {
        // The cookie is checked before the body is read: without a sign-in in progress the answer is 401 whatever was sent.
        var session = await SignInSession.ReadAsync(http);
        if (session is null)
            throw new AppException(ErrorCode.Unauthenticated, "Start signing in again: this sign-in has expired.");
        RequireBrowser(http, config);
        if (session.Step != SignInStep.SecondFactor)
            throw new AppException(ErrorCode.Unauthenticated, "This sign-in is not waiting for a code.");
        var body = await ReadBodyAsync<SecondFactorRequest>(http);
        var code = body.Code?.Trim();
        var recovery = body.RecoveryCode?.Trim();
        if ((code is null) == (recovery is null) || (code is not null && !IsSixDigits(code)) || (recovery is { Length: < 10 or > 11 }))
            throw new AppException(ErrorCode.MalformedRequest, "Enter the six-digit code from your authenticator app, or one recovery code.");

        var user = await users.FindByIdAsync(session.UserId.ToString());
        if (user is null || user.SecurityStamp != session.SecurityStamp)
        {
            await SignInSession.EndAsync(http);
            throw new AppException(ErrorCode.Unauthenticated, "Start signing in again.");
        }
        if (await users.IsLockedOutAsync(user))
        {
            await SignInSession.EndAsync(http);
            throw Locked();
        }

        var now = clock.GetUtcNow();
        bool accepted;
        if (code is not null)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(code));
            var reused = user.LastOneTimeCodeHash is { } last && user.LastOneTimeCodeAt > now - CodeReuseWindow
                && CryptographicOperations.FixedTimeEquals(last, hash);
            accepted = !reused && await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code);
            if (accepted)
            {
                user.LastOneTimeCodeHash = hash;
                user.LastOneTimeCodeAt = now;
            }
        }
        else
            accepted = (await users.RedeemTwoFactorRecoveryCodeAsync(user, recovery!)).Succeeded;

        if (!accepted)
        {
            if (await FailAsync(http, users, log, user))
                throw Locked();
            throw InvalidCredentials();
        }

        user.LastSignInAt = now;
        await users.ResetAccessFailedCountAsync(user);
        await users.UpdateAsync(user);
        if (recovery is not null)
            await log.WriteAsync(SecurityEventTypes.RecoveryCodeUsed, user.Id);
        await log.WriteAsync(SecurityEventTypes.SignInSucceeded, user.Id);
        // "otp" for an authenticator code; a recovery code is a second factor too, recorded as "mfa" (both accepted, IAM-002).
        await SignInSession.IssueAsync(http, user, SignInStep.Complete, ["pwd", code is not null ? "otp" : "mfa"], now);
        return Results.Ok(new SignInStateResponse(SignInStep.Complete));
    }

    private static async Task<IResult> SessionAsync(HttpContext http, UserManager<AccountUser> users)
    {
        var session = await SignInSession.ReadAsync(http);
        var user = session is null ? null : await users.FindByIdAsync(session.UserId.ToString());
        if (session is null || user is null || user.SecurityStamp != session.SecurityStamp)
            return Results.Ok(new AccountSessionResponse(false, null, null, null));
        return Results.Ok(new AccountSessionResponse(session.Step == SignInStep.Complete, session.Step == SignInStep.Complete ? null : session.Step,
            user.UserName, user.DisplayName));
    }

    private static async Task<IResult> SignOutAsync(HttpContext http, IConfiguration config)
    {
        RequireBrowser(http, config);
        await SignInSession.EndAsync(http);
        return Results.NoContent();
    }

    /// <summary>Counts a failed password or code (lockout after five in a row, 15 minutes); true when this failure locked the account.</summary>
    internal static async Task<bool> FailAsync(HttpContext http, UserManager<AccountUser> users, SecurityEventLog log, AccountUser user)
    {
        await users.AccessFailedAsync(user);
        await log.WriteAsync(SecurityEventTypes.SignInFailed, user.Id);
        if (!await users.IsLockedOutAsync(user))
            return false;
        await log.WriteAsync(SecurityEventTypes.AccountLocked, user.Id);
        await SignInSession.EndAsync(http);
        return true;
    }

    /// <summary>
    /// Sign-in steps answer browsers of this platform only: the custom header cannot be added by another site's form or script without
    /// passing CORS, and an Origin, when sent, must be an allowed one (IDN-004).
    /// </summary>
    public static void RequireBrowser(HttpContext http, IConfiguration config)
    {
        if (http.Request.Headers[BrowserHeader] != BrowserHeaderValue)
            throw AppException.Forbidden("This request must come from the TrustedInventory web app.");
        var origin = http.Request.Headers.Origin.ToString();
        if (origin.Length == 0)
            return;
        var allowed = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        var own = $"{http.Request.Scheme}://{http.Request.Host}";
        if (!allowed.Contains(origin, StringComparer.OrdinalIgnoreCase) && !string.Equals(origin, own, StringComparison.OrdinalIgnoreCase))
            throw AppException.Forbidden("This request must come from the TrustedInventory web app.");
    }

    internal static async Task<T> ReadBodyAsync<T>(HttpContext http)
    {
        try
        {
            return await http.Request.ReadFromJsonAsync<T>(JsonDefaults.Options)
                ?? throw new AppException(ErrorCode.MalformedRequest, "A request body is required.");
        }
        catch (JsonException)
        {
            throw new AppException(ErrorCode.MalformedRequest, "The request body is not valid.");
        }
    }

    internal static bool IsSixDigits(string code) => code.Length == 6 && code.All(char.IsAsciiDigit);

    internal static AppException InvalidCredentials() =>
        new(ErrorCode.InvalidCredentials, "The username, password or code is not correct.");

    internal static AppException Locked() =>
        new(ErrorCode.AccountLocked, "Too many failed attempts. The account is locked for 15 minutes.");
}
