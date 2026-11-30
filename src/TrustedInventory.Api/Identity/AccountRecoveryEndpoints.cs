using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TrustedInventory.Api.Endpoints;
using TrustedInventory.Api.Http;
using TrustedInventory.Api.Security;
using TrustedInventory.Application.Administration;
using TrustedInventory.Application.Common;
using TrustedInventory.Application.Errors;
using TrustedInventory.Domain.Security;
using TrustedInventory.Infrastructure.Identity;

namespace TrustedInventory.Api.Identity;

public sealed record PasswordResetRequest(Guid UserId, string Token, string NewPassword);
public sealed record AuthenticatorResetRequest(string Reason, string ReauthToken);
public sealed record PlatformUserResponse(Guid Id, int Version, string Username, string Email, string DisplayName, bool EmailConfirmed,
    bool AuthenticatorEnrolled, int RecoveryCodesLeft, DateTimeOffset? LockedUntil, DateTimeOffset CreatedAt) : IVersioned;

/// <summary>
/// Account recovery (DEC-114 stage 4): a forgotten password by emailed link (IDN-005), and an authenticator reset by a platform
/// administrator when the phone and the recovery codes are both lost (IDN-006).
/// </summary>
public static class AccountRecoveryEndpoints
{
    private const string InternalProvider = "[AspNetUserStore]";

    public static void MapAccountRecovery(this RouteGroupBuilder anonymousAccount)
    {
        anonymousAccount.MapPost("/password-reset-requests", RequestResetAsync).WithName("requestPasswordReset").Produces(StatusCodes.Status202Accepted);
        anonymousAccount.MapPost("/password-resets", ResetAsync).WithName("resetPassword").Produces<SignInStateResponse>();
    }

    public static void MapPlatformIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var users = app.MapGroup("/platform/v1/users")
            .RequireAuthorization(p => PlatformEndpoints.PlatformPolicy(p, PlatformEndpoints.AdministratorsKey));
        users.MapGet("", ListUsersAsync).WithName("listPlatformUsers").RequirePermission(Permissions.PlatformIdentityManage)
            .Produces<Page<PlatformUserResponse>>();
        users.MapPost("/{id:guid}/authenticator-reset", ResetAuthenticatorAsync).WithName("resetUserAuthenticator")
            .RequirePermission(Permissions.PlatformIdentityManage).Produces<PlatformUserResponse>();
    }

    /// <summary>Always 202 (IDN-005): a link goes only to a confirmed account, at most one a minute, and the answer never says which.</summary>
    private static async Task<IResult> RequestResetAsync(HttpContext http, EmailAddressRequest body, UserManager<AccountUser> users,
        IdentityMailOutbox mail, SecurityEventLog log, IConfiguration config)
    {
        AccountEndpoints.RequireBrowser(http, config);
        var email = (body.Email ?? "").Trim();
        if (!AccountRegistrationEndpoints.IsEmail(email))
            throw new AppException(ErrorCode.MalformedRequest, "Enter a valid email address.");
        if (await users.FindByEmailAsync(email) is { EmailConfirmed: true } user
            && !await mail.SentRecentlyAsync(EmailKinds.ResetPassword, user.Id, TimeSpan.FromMinutes(1)))
        {
            var token = await users.GeneratePasswordResetTokenAsync(user);
            var link = AccountRegistrationEndpoints.WebLink(config, $"/reset-password?user={user.Id}&token={Uri.EscapeDataString(token)}");
            await mail.EnqueueAsync(EmailKinds.ResetPassword, user.Email!, user.Id, IdentityMailTemplates.ResetPassword(user.DisplayName, link));
            await log.WriteAsync(SecurityEventTypes.PasswordResetRequested, user.Id);
        }
        return Results.Accepted();
    }

    /// <summary>
    /// Sets a new password from the emailed link. Resetting renews the security stamp, so the link works once and every sign-in session of
    /// the account ends; a lockout is lifted, since the email proved who is asking. The authenticator is still needed to sign in.
    /// </summary>
    private static async Task<IResult> ResetAsync(HttpContext http, PasswordResetRequest body, UserManager<AccountUser> users,
        SecurityEventLog log, TimeProvider clock, IConfiguration config)
    {
        AccountEndpoints.RequireBrowser(http, config);
        var user = await users.FindByIdAsync(body.UserId.ToString());
        if (user is null || string.IsNullOrEmpty(body.Token))
            throw AccountRegistrationEndpoints.LinkInvalid();
        var result = await users.ResetPasswordAsync(user, body.Token, body.NewPassword ?? "");
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "InvalidToken"))
                throw AccountRegistrationEndpoints.LinkInvalid();
            throw new AppException(ErrorCode.ValidationFailed, "Choose a different password.",
                result.Errors.Select(e => new FieldError("newPassword", ErrorCode.ValidationFailed, e.Description)).ToList());
        }
        user.PasswordChangedAt = clock.GetUtcNow();
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        AccountRegistrationEndpoints.CheckIdentity(await users.UpdateAsync(user));
        await log.WriteAsync(SecurityEventTypes.PasswordReset, user.Id);
        await SignInSession.EndAsync(http);
        return Results.Ok(new SignInStateResponse(SignInStep.SignIn));
    }

    private static async Task<IResult> ListUsersAsync(UserManager<AccountUser> users, ICursorCodec cursors, [AsParameters] ListQuery q,
        [FromQuery] string? search, CancellationToken ct)
    {
        var page = q.ToPage();
        page.EnsureSupportedSort();
        var limit = page.EffectiveLimit;
        var term = search?.Trim().ToUpperInvariant() ?? "";
        if (term.Length > 254)
            throw AppException.Validation("search", "Search for at most 254 characters.");
        var filterKey = "platform-users|" + term;
        var query = users.Users.AsNoTracking();
        if (term.Length > 0)
            query = query.Where(u => u.NormalizedUserName!.Contains(term) || u.NormalizedEmail!.Contains(term));
        if (page.Cursor is { } cursor)
        {
            var p = cursors.Decode(cursor, filterKey);
            query = query.Where(u => u.CreatedAt < p.CreatedAt || (u.CreatedAt == p.CreatedAt && u.Id.CompareTo(p.Id) < 0));
        }
        var rows = await query.OrderByDescending(u => u.CreatedAt).ThenByDescending(u => u.Id).Take(limit + 1).ToListAsync(ct);
        string? next = null;
        if (rows.Count > limit)
        {
            rows.RemoveAt(limit);
            next = cursors.Encode(new CursorPosition(rows[^1].CreatedAt, rows[^1].Id), filterKey);
        }
        var items = new List<PlatformUserResponse>(rows.Count);
        foreach (var user in rows)
            items.Add(await ToResponseAsync(users, user));
        return Results.Ok(new Page<PlatformUserResponse>(items, next));
    }

    /// <summary>
    /// IDN-006: a platform administrator, freshly re-authenticated, with a reason and the current version, never on their own account.
    /// Removes the authenticator and recovery codes, ends the user's sign-in sessions, lifts a lockout, records who and why, and tells
    /// the user by email. The user enrols a new authenticator at their next sign-in.
    /// </summary>
    private static async Task<IResult> ResetAuthenticatorAsync(HttpContext http, Guid id, AuthenticatorResetRequest body,
        UserManager<AccountUser> users, IReauthVerifier reauth, IdentityMailOutbox mail, SecurityEventLog log, IConfiguration config,
        CancellationToken ct)
    {
        var caller = PlatformEndpoints.Caller(http).Subject;
        var version = Conventions.IfMatch(http);
        var reason = body.Reason?.Trim() ?? "";
        if (reason.Length is 0 or > 1000)
            throw AppException.Validation("reason", "Give the reason for the reset (up to 1000 characters).");
        await reauth.VerifyAsync(body.ReauthToken ?? "", caller, ct);
        // Who is asking decides this, not whether the account exists here: never one's own account.
        if (string.Equals(id.ToString(), caller, StringComparison.OrdinalIgnoreCase))
            throw AppException.Forbidden("You cannot reset your own authenticator; another administrator has to.");
        var user = await users.FindByIdAsync(id.ToString()) ?? throw AppException.NotFound("The account");
        if (user.Version != version)
            throw AppException.VersionConflict();

        await users.RemoveAuthenticationTokenAsync(user, InternalProvider, "AuthenticatorKey");
        await users.RemoveAuthenticationTokenAsync(user, InternalProvider, "RecoveryCodes");
        user.TwoFactorEnabled = false;
        user.LastOneTimeCodeHash = null;
        user.LastOneTimeCodeAt = null;
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        user.Version++;
        // Saves the changes above and ends every sign-in session; a concurrent reset fails on the version and answers 412.
        if (!(await users.UpdateSecurityStampAsync(user)).Succeeded)
            throw AppException.VersionConflict();
        await log.WriteAsync(SecurityEventTypes.AuthenticatorReset, user.Id, actorSubject: caller, reason: reason, ct: ct);
        await mail.EnqueueAsync(EmailKinds.AuthenticatorReset, user.Email!, user.Id,
            IdentityMailTemplates.AuthenticatorReset(user.DisplayName, AccountRegistrationEndpoints.WebLink(config, "/login")), ct);
        return Conventions.Ok(http, await ToResponseAsync(users, user));
    }

    private static async Task<PlatformUserResponse> ToResponseAsync(UserManager<AccountUser> users, AccountUser user) =>
        new(user.Id, user.Version, user.UserName!, user.Email!, user.DisplayName, user.EmailConfirmed, user.TwoFactorEnabled,
            user.TwoFactorEnabled ? await users.CountRecoveryCodesAsync(user) : 0,
            await users.IsLockedOutAsync(user) ? user.LockoutEnd : null, user.CreatedAt);
}
