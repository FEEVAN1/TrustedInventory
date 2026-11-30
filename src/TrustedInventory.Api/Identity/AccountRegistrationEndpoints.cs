using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using TrustedInventory.Application.Administration;
using TrustedInventory.Application.Errors;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

public sealed record AccountRegistrationRequest(string Username, string Email, string DisplayName, string Password, string? ReturnTo = null);
public sealed record EmailConfirmationRequest(Guid UserId, string Token);
public sealed record EmailAddressRequest(string Email);
public sealed record AuthenticatorSetupResponse(string SharedKey, string OtpauthUri);
public sealed record AuthenticatorEnrolmentRequest(string Code);
public sealed record RecoveryCodesResponse(IReadOnlyList<string> Codes, DateTimeOffset GeneratedAt);
public sealed record AccountSecurityResponse(string Username, string Email, bool EmailConfirmed, bool AuthenticatorEnrolled, int RecoveryCodesLeft,
    DateTimeOffset? PasswordChangedAt, DateTimeOffset? LastSignInAt);
public sealed record PasswordChangeRequest(string CurrentPassword, string NewPassword);
public sealed record RecoveryCodesRegenerationRequest(string ReauthToken);

/// <summary>
/// Accounts (DEC-114 stage 3): registration with email confirmation (IDN-002), authenticator enrolment with recovery codes (IDN-003),
/// and the signed-in security summary, password change and new recovery codes.
/// </summary>
public static partial class AccountRegistrationEndpoints
{
    /// <summary>Recovery codes are ten random codes in the contract's form XXXXX-XXXXX, from an alphabet without look-alike characters.</summary>
    public const int RecoveryCodeCount = 10;
    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static void MapAccountRegistration(this RouteGroupBuilder anonymousAccount, IEndpointRouteBuilder api)
    {
        anonymousAccount.MapPost("/registrations", RegisterAsync).WithName("registerAccount").Produces<SignInStateResponse>(StatusCodes.Status202Accepted);
        anonymousAccount.MapPost("/email-confirmations", ConfirmEmailAsync).WithName("confirmEmail").Produces<SignInStateResponse>();
        anonymousAccount.MapPost("/email-confirmations/resend", ResendAsync).WithName("resendEmailConfirmation").Produces(StatusCodes.Status202Accepted);
        anonymousAccount.MapGet("/authenticator-setup", AuthenticatorSetupAsync).WithName("getAuthenticatorSetup").Produces<AuthenticatorSetupResponse>();
        anonymousAccount.MapPost("/authenticator", EnrolAsync).WithName("enrolAuthenticator")
            .Accepts<AuthenticatorEnrolmentRequest>("application/json").Produces<RecoveryCodesResponse>();

        // Signed in: the default bearer policy (authenticated, MFA) of the /api/v1 group applies.
        api.MapGet("/account/security", SecurityAsync).WithName("getAccountSecurity").Produces<AccountSecurityResponse>();
        api.MapPost("/account/password", ChangePasswordAsync).WithName("changePassword").Produces(StatusCodes.Status204NoContent);
        api.MapPost("/account/recovery-codes", RegenerateCodesAsync).WithName("regenerateRecoveryCodes").Produces<RecoveryCodesResponse>();
    }

    private static async Task<IResult> RegisterAsync(HttpContext http, AccountRegistrationRequest body, UserManager<AccountUser> users,
        IdentityMailOutbox mail, SecurityEventLog log, TimeProvider clock, IConfiguration config)
    {
        AccountEndpoints.RequireBrowser(http, config);
        var userName = (body.Username ?? "").Trim().ToLowerInvariant();
        var email = (body.Email ?? "").Trim();
        var displayName = (body.DisplayName ?? "").Trim();
        var returnTo = ValidReturnTo(body.ReturnTo);
        var errors = new List<FieldError>();
        if (!UserNamePattern().IsMatch(userName))
            errors.Add(Field("username", "Use 3 to 64 lowercase letters, digits, dots, underscores or hyphens, starting with a letter or digit."));
        if (!IsEmail(email))
            errors.Add(Field("email", "Enter a valid email address."));
        if (displayName.Length is 0 or > 200)
            errors.Add(Field("displayName", "Enter your name (up to 200 characters)."));
        if (string.IsNullOrEmpty(body.Password) || body.Password.Length is < 12 or > 256)
            errors.Add(Field("password", "Use a password of at least 12 characters."));
        if (errors.Count > 0)
            throw new AppException(ErrorCode.ValidationFailed, "Some fields need attention.", errors);

        // The username is checked first, so its answer is the same whether or not the email address has an account.
        if (await users.FindByNameAsync(userName) is not null)
            throw new AppException(ErrorCode.UsernameTaken, "That username is taken. Choose another one.");
        if (await users.FindByEmailAsync(email) is { } existing)
        {
            if (!await mail.SentRecentlyAsync(EmailKinds.AlreadyRegistered, existing.Id, TimeSpan.FromMinutes(10)))
                await mail.EnqueueAsync(EmailKinds.AlreadyRegistered, existing.Email!, existing.Id,
                    IdentityMailTemplates.AlreadyRegistered(existing.DisplayName, WebLink(config, "/login"), WebLink(config, "/forgot-password")));
            return Results.Accepted(value: new SignInStateResponse(SignInStep.VerifyEmail, returnTo));
        }

        var user = new AccountUser
        {
            Id = Guid.CreateVersion7(),
            UserName = userName,
            Email = email,
            DisplayName = displayName,
            CreatedAt = clock.GetUtcNow(),
            LockoutEnabled = true,
        };
        var created = await users.CreateAsync(user, body.Password);
        if (!created.Succeeded)
        {
            if (created.Errors.Any(e => e.Code is "DuplicateUserName"))
                throw new AppException(ErrorCode.UsernameTaken, "That username is taken. Choose another one.");
            if (created.Errors.Any(e => e.Code is "DuplicateEmail"))
                return Results.Accepted(value: new SignInStateResponse(SignInStep.VerifyEmail, returnTo)); // a concurrent registration
            throw new AppException(ErrorCode.ValidationFailed, "Some fields need attention.",
                created.Errors.Select(e => Field(e.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "username", e.Description)).ToList());
        }
        await log.WriteAsync(SecurityEventTypes.AccountRegistered, user.Id);
        await QueueConfirmationAsync(users, mail, user, returnTo, config);
        return Results.Accepted(value: new SignInStateResponse(SignInStep.VerifyEmail, returnTo));
    }

    private static async Task<IResult> ConfirmEmailAsync(HttpContext http, EmailConfirmationRequest body, UserManager<AccountUser> users,
        SecurityEventLog log, IConfiguration config)
    {
        AccountEndpoints.RequireBrowser(http, config);
        var user = await users.FindByIdAsync(body.UserId.ToString());
        if (user is null || string.IsNullOrEmpty(body.Token))
            throw LinkInvalid();
        if (user.EmailConfirmed)
            throw new AppException(ErrorCode.LinkInvalid, "This email address is already confirmed. Sign in to continue.");
        if (!(await users.ConfirmEmailAsync(user, body.Token)).Succeeded)
            throw LinkInvalid();
        await log.WriteAsync(SecurityEventTypes.EmailConfirmed, user.Id);
        return Results.Ok(new SignInStateResponse(SignInStep.SignIn));
    }

    private static async Task<IResult> ResendAsync(HttpContext http, EmailAddressRequest body, UserManager<AccountUser> users,
        IdentityMailOutbox mail, IConfiguration config)
    {
        AccountEndpoints.RequireBrowser(http, config);
        var email = (body.Email ?? "").Trim();
        if (!IsEmail(email))
            throw new AppException(ErrorCode.MalformedRequest, "Enter a valid email address.");
        // Always 202: the answer never says whether the address has an account (IDN-004).
        if (await users.FindByEmailAsync(email) is { EmailConfirmed: false } user
            && !await mail.SentRecentlyAsync(EmailKinds.ConfirmEmail, user.Id, TimeSpan.FromMinutes(1)))
            await QueueConfirmationAsync(users, mail, user, null, config);
        return Results.Accepted();
    }

    private static async Task<IResult> AuthenticatorSetupAsync(HttpContext http, UserManager<AccountUser> users, IUserStore<AccountUser> store)
    {
        var user = await EnrolmentUserAsync(http, users);
        // One key per enrolment: asking again before confirming returns the same key, so a reload never breaks the QR code.
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            // Not ResetAuthenticatorKeyAsync: that also renews the security stamp, which would end this very sign-in.
            key = users.GenerateNewAuthenticatorKey();
            await ((IUserAuthenticatorKeyStore<AccountUser>)store).SetAuthenticatorKeyAsync(user, key, http.RequestAborted);
            CheckIdentity(await users.UpdateAsync(user));
        }
        var grouped = string.Join(' ', Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4))));
        var label = Uri.EscapeDataString($"TrustedInventory:{user.UserName}");
        var uri = $"otpauth://totp/{label}?secret={key}&issuer=TrustedInventory&algorithm=SHA1&digits=6&period=30";
        return Results.Ok(new AuthenticatorSetupResponse(grouped, uri));
    }

    private static async Task<IResult> EnrolAsync(HttpContext http, UserManager<AccountUser> users, IUserStore<AccountUser> store,
        SecurityEventLog log, TimeProvider clock, IConfiguration config)
    {
        var user = await EnrolmentUserAsync(http, users);
        AccountEndpoints.RequireBrowser(http, config);
        var body = await AccountEndpoints.ReadBodyAsync<AuthenticatorEnrolmentRequest>(http);
        var code = body.Code?.Trim() ?? "";
        if (!AccountEndpoints.IsSixDigits(code))
            throw new AppException(ErrorCode.MalformedRequest, "Enter the six-digit code from your authenticator app.");
        if (await users.IsLockedOutAsync(user))
            throw AccountEndpoints.Locked();
        if (string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(user))
            || !await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code))
        {
            if (await AccountEndpoints.FailAsync(http, users, log, user))
                throw AccountEndpoints.Locked();
            throw AccountEndpoints.InvalidCredentials();
        }

        var now = clock.GetUtcNow();
        var codes = await ReplaceRecoveryCodesAsync(store, user);
        user.TwoFactorEnabled = true;
        user.LastOneTimeCodeHash = SHA256.HashData(Encoding.UTF8.GetBytes(code));
        user.LastOneTimeCodeAt = now;
        user.LastSignInAt = now;
        user.AccessFailedCount = 0;
        CheckIdentity(await users.UpdateAsync(user));
        await log.WriteAsync(SecurityEventTypes.AuthenticatorEnrolled, user.Id);
        await log.WriteAsync(SecurityEventTypes.SignInSucceeded, user.Id);
        await SignInSession.IssueAsync(http, user, SignInStep.Complete, ["pwd", "otp"], now);
        return Results.Ok(new RecoveryCodesResponse(codes, now));
    }

    private static async Task<IResult> SecurityAsync(HttpContext http, UserManager<AccountUser> users)
    {
        var user = await SignedInUserAsync(http, users);
        return Results.Ok(new AccountSecurityResponse(user.UserName!, user.Email!, user.EmailConfirmed, user.TwoFactorEnabled,
            await users.CountRecoveryCodesAsync(user), user.PasswordChangedAt, user.LastSignInAt));
    }

    private static async Task<IResult> ChangePasswordAsync(HttpContext http, PasswordChangeRequest body, UserManager<AccountUser> users,
        SecurityEventLog log, TimeProvider clock)
    {
        var user = await SignedInUserAsync(http, users);
        if (await users.IsLockedOutAsync(user))
            throw AccountEndpoints.Locked();
        if (string.IsNullOrEmpty(body.CurrentPassword) || !await users.CheckPasswordAsync(user, body.CurrentPassword))
        {
            await users.AccessFailedAsync(user);
            await log.WriteAsync(SecurityEventTypes.SignInFailed, user.Id);
            if (await users.IsLockedOutAsync(user))
            {
                await log.WriteAsync(SecurityEventTypes.AccountLocked, user.Id);
                throw AccountEndpoints.Locked();
            }
            throw AppException.Forbidden("The current password is not correct.");
        }
        // ChangePasswordAsync also renews the security stamp, which ends every sign-in session of the account.
        var changed = await users.ChangePasswordAsync(user, body.CurrentPassword, body.NewPassword ?? "");
        if (!changed.Succeeded)
            throw new AppException(ErrorCode.ValidationFailed, "Choose a different password.",
                changed.Errors.Select(e => Field("newPassword", e.Description)).ToList());
        user.PasswordChangedAt = clock.GetUtcNow();
        CheckIdentity(await users.UpdateAsync(user));
        await log.WriteAsync(SecurityEventTypes.PasswordChanged, user.Id);
        return Results.NoContent();
    }

    private static async Task<IResult> RegenerateCodesAsync(HttpContext http, RecoveryCodesRegenerationRequest body, UserManager<AccountUser> users,
        IUserStore<AccountUser> store, IReauthVerifier reauth, SecurityEventLog log, TimeProvider clock)
    {
        var user = await SignedInUserAsync(http, users);
        await reauth.VerifyAsync(body.ReauthToken ?? "", user.Id.ToString(), http.RequestAborted);
        if (!user.TwoFactorEnabled)
            throw AppException.Forbidden("Set up an authenticator app first.");
        var codes = await ReplaceRecoveryCodesAsync(store, user);
        CheckIdentity(await users.UpdateAsync(user));
        await log.WriteAsync(SecurityEventTypes.RecoveryCodesRegenerated, user.Id);
        return Results.Ok(new RecoveryCodesResponse(codes, clock.GetUtcNow()));
    }

    private static async Task QueueConfirmationAsync(UserManager<AccountUser> users, IdentityMailOutbox mail, AccountUser user, string? returnTo,
        IConfiguration config)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        var link = WebLink(config, $"/verify-email?user={user.Id}&token={Uri.EscapeDataString(token)}"
            + (returnTo is null ? "" : $"&return={Uri.EscapeDataString(returnTo)}"));
        await mail.EnqueueAsync(EmailKinds.ConfirmEmail, user.Email!, user.Id, IdentityMailTemplates.ConfirmEmail(user.DisplayName, link));
    }

    /// <summary>Ten new codes; the store keeps only their hashes and drops every earlier code.</summary>
    private static async Task<IReadOnlyList<string>> ReplaceRecoveryCodesAsync(IUserStore<AccountUser> store, AccountUser user)
    {
        var codes = Enumerable.Range(0, RecoveryCodeCount).Select(_ =>
        {
            var chars = RandomNumberGenerator.GetString(RecoveryAlphabet, 10);
            return $"{chars[..5]}-{chars[5..]}";
        }).ToList();
        await ((IUserTwoFactorRecoveryCodeStore<AccountUser>)store).ReplaceCodesAsync(user, codes, CancellationToken.None);
        return codes;
    }

    private static async Task<AccountUser> EnrolmentUserAsync(HttpContext http, UserManager<AccountUser> users)
    {
        var session = await SignInSession.ReadAsync(http)
            ?? throw new AppException(ErrorCode.Unauthenticated, "Start signing in again: this sign-in has expired.");
        var user = await users.FindByIdAsync(session.UserId.ToString());
        if (user is null || user.SecurityStamp != session.SecurityStamp)
        {
            await SignInSession.EndAsync(http);
            throw new AppException(ErrorCode.Unauthenticated, "Start signing in again.");
        }
        if (session.Step != SignInStep.EnrolAuthenticator || user.TwoFactorEnabled)
            throw new AppException(ErrorCode.InvalidState, "An authenticator is already set up for this account.");
        return user;
    }

    /// <summary>The account behind the bearer token; 404 for a subject this identity store does not hold.</summary>
    private static async Task<AccountUser> SignedInUserAsync(HttpContext http, UserManager<AccountUser> users) =>
        http.User.FindFirst("sub")?.Value is { } subject && Guid.TryParse(subject, out _) && await users.FindByIdAsync(subject) is { } user
            ? user
            : throw AppException.NotFound("This account");

    internal static string WebLink(IConfiguration config, string path) => config["Identity:WebAppUrl"]!.TrimEnd('/') + path;

    private static string? ValidReturnTo(string? value) =>
        value is { Length: > 0 and <= 512 } v && v.StartsWith('/') && !v.StartsWith("//", StringComparison.Ordinal) ? v : null;

    internal static bool IsEmail(string value) =>
        value.Length is >= 3 and <= 254 && MailAddress.TryCreate(value, out var parsed) && parsed.Address == value;

    private static FieldError Field(string field, string message) => new(field, ErrorCode.ValidationFailed, message);

    internal static AppException LinkInvalid() =>
        new(ErrorCode.LinkInvalid, "This link is not valid or has expired. Ask for a new one.");

    internal static void CheckIdentity(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new AppException(ErrorCode.RetryableConflict, "The account changed at the same time. Try again.");
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{2,63}$")]
    private static partial Regex UserNamePattern();
}
