namespace TrustedInventory.Infrastructure.Identity;

/// <summary>Event types of the identity security log (docs/enums.md SecurityEventType, IDN-007).</summary>
public static class SecurityEventTypes
{
    public const string AccountRegistered = nameof(AccountRegistered);
    public const string EmailConfirmed = nameof(EmailConfirmed);
    public const string SignInSucceeded = nameof(SignInSucceeded);
    public const string SignInFailed = nameof(SignInFailed);
    public const string AccountLocked = nameof(AccountLocked);
    public const string AuthenticatorEnrolled = nameof(AuthenticatorEnrolled);
    public const string RecoveryCodeUsed = nameof(RecoveryCodeUsed);
    public const string RecoveryCodesRegenerated = nameof(RecoveryCodesRegenerated);
    public const string PasswordChanged = nameof(PasswordChanged);
    public const string PasswordResetRequested = nameof(PasswordResetRequested);
    public const string PasswordReset = nameof(PasswordReset);
    public const string AuthenticatorReset = nameof(AuthenticatorReset);
}

/// <summary>
/// Writes the append-only security log (IDN-007). Callers pass only what happened and to whom: never a password, key, code, token or
/// the username someone typed for an unknown account.
/// </summary>
public sealed class SecurityEventLog(IdentityDb db, TimeProvider clock)
{
    public async Task WriteAsync(string eventType, Guid? userId, string? actorSubject = null, string? reason = null, CancellationToken ct = default)
    {
        db.SecurityEvents.Add(new SecurityEvent
        {
            Id = Guid.CreateVersion7(),
            OccurredAt = clock.GetUtcNow(),
            EventType = eventType,
            UserId = userId,
            ActorSubject = actorSubject,
            Reason = reason,
        });
        await db.SaveChangesAsync(ct);
    }
}
