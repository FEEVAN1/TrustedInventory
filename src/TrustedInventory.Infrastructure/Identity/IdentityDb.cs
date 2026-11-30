using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace TrustedInventory.Infrastructure.Identity;

/// <summary>
/// A person's account in the platform's own identity store (DEC-114). The id is the OIDC subject (<c>sub</c>) that memberships,
/// audit and the platform subject lists already use. Passwords are kept only as Identity's salted PBKDF2 hash.
/// </summary>
public sealed class AccountUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";

    /// <summary>Optimistic concurrency version of the account's security state (contract <c>PlatformUser.version</c>, ETag).</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PasswordChangedAt { get; set; }
    public DateTimeOffset? LastSignInAt { get; set; }

    /// <summary>SHA-256 of the last authenticator code accepted, so the same code is refused for the rest of its window (IDN-003).</summary>
    public byte[]? LastOneTimeCodeHash { get; set; }
    public DateTimeOffset? LastOneTimeCodeAt { get; set; }
}

/// <summary>Append-only security log (IDN-007). Holds no passwords, keys, codes or tokens.</summary>
public sealed class SecurityEvent
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string EventType { get; set; } = "";
    public Guid? UserId { get; set; }

    /// <summary>Who acted when it was not the account holder (an administrator's subject for an authenticator reset).</summary>
    public string? ActorSubject { get; set; }

    public string? Reason { get; set; }
}

/// <summary>
/// One queued identity email (DEC-114): confirmation, reset and notices. The content, which may hold a single-use link, is stored
/// encrypted with Data Protection and cleared once the message is sent.
/// </summary>
public sealed class IdentityEmail
{
    public Guid Id { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>docs/enums.md EmailKind.</summary>
    public string Kind { get; set; } = "";
    public string Recipient { get; set; } = "";
    public Guid? UserId { get; set; }
    public string? ProtectedContent { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? LastError { get; set; }
}

/// <summary>Data Protection key ring (sign-in cookies, emailed link tokens, encrypted authenticator keys), kept with the accounts
/// so sign-ins and links survive restarts and container rebuilds.</summary>
public sealed class DataProtectionKeyRecord
{
    public int Id { get; set; }
    public string? FriendlyName { get; set; }
    public string Xml { get; set; } = "";
}

/// <summary>
/// The identity schema <c>idp</c>: accounts (ASP.NET Core Identity, users only, no roles: platform roles stay configuration and
/// tenant roles stay memberships), OpenIddict applications, authorizations, scopes and tokens, the security log and the Data
/// Protection keys. Only the <c>ti_identity</c> login reaches it (IDN-008). The tables are created by db/migrations, not by EF.
/// </summary>
public sealed class IdentityDb(DbContextOptions<IdentityDb> options) : IdentityUserContext<AccountUser, Guid>(options)
{
    public const string Schema = "idp";

    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<DataProtectionKeyRecord> DataProtectionKeys => Set<DataProtectionKeyRecord>();
    public DbSet<IdentityEmail> Emails => Set<IdentityEmail>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.UseOpenIddict<Guid>();
        builder.HasDefaultSchema(Schema);

        builder.Entity<AccountUser>(u =>
        {
            u.ToTable("user");
            u.Property(x => x.UserName).HasMaxLength(64);
            u.Property(x => x.NormalizedUserName).HasMaxLength(64);
            u.Property(x => x.Email).HasMaxLength(254);
            u.Property(x => x.NormalizedEmail).HasMaxLength(254);
            u.Property(x => x.DisplayName).HasMaxLength(200);
            u.Property(x => x.Version).IsConcurrencyToken();
            u.HasIndex(x => x.NormalizedEmail).IsUnique();
        });
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("user_claim");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("user_login");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("user_token");
        builder.Entity<SecurityEvent>(e =>
        {
            e.ToTable("security_event");
            e.Property(x => x.EventType).HasMaxLength(64);
            e.Property(x => x.ActorSubject).HasMaxLength(255);
            e.Property(x => x.Reason).HasMaxLength(1000);
        });
        builder.Entity<DataProtectionKeyRecord>().ToTable("data_protection_key");
        builder.Entity<IdentityEmail>(e =>
        {
            e.ToTable("email_outbox");
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Recipient).HasMaxLength(254);
            e.Property(x => x.LastError).HasMaxLength(500);
            e.HasIndex(x => new { x.SentAt, x.NextAttemptAt });
        });

        // OpenIddict's own tables, renamed into the schema's convention.
        foreach (var entity in builder.Model.GetEntityTypes())
        {
            var table = entity.GetTableName();
            if (table is not null && table.StartsWith("OpenIddict", StringComparison.Ordinal))
                entity.SetTableName("oidc_" + Snake(table["OpenIddict".Length..].TrimEnd('s')));
            foreach (var property in entity.GetProperties())
                property.SetColumnName(Snake(property.Name));
            foreach (var key in entity.GetKeys())
                key.SetName(Snake(key.GetName() ?? ""));
            foreach (var fk in entity.GetForeignKeys())
                fk.SetConstraintName(Snake(fk.GetConstraintName() ?? ""));
            foreach (var index in entity.GetIndexes())
                index.SetDatabaseName(Snake(index.GetDatabaseName() ?? ""));
        }
    }

    /// <summary>PascalCase to snake_case (AccessFailedCount → access_failed_count).</summary>
    public static string Snake(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && name[i - 1] != '_' && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
                sb.Append(c);
        }
        return sb.ToString();
    }
}
