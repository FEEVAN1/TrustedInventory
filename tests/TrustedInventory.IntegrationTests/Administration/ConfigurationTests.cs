using System.Net;
using TrustedInventory.IntegrationTests.Medical;
using TrustedInventory.IntegrationTests.Organization;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Administration;

[Collection(ApiTestGroup.Name)]
public sealed class ConfigurationTests(ApiFixture fx)
{
    private static object Settings(int reservationHours = 12, int overReceipt = 0, int minShelfLife = 30, int retentionDays = 7,
        int approvalMinutes = 30, int intervalSeconds = 60, int staleSeconds = 300, int skewSeconds = 60) => new
    {
        reservationExpiryHours = reservationHours,
        defaultMinRemainingShelfLifeDays = minShelfLife,
        overReceiptTolerancePercent = overReceipt,
        approvalExpiryMinutes = approvalMinutes,
        idempotencyRetentionDays = retentionDays,
        telemetry = new { readingIntervalSeconds = intervalSeconds, staleAfterSeconds = staleSeconds, futureSkewSeconds = skewSeconds },
    };

    [Fact]
    [Trait("Requirement", "CFG-001")]
    [Trait("Requirement", "STK-008")]
    [Trait("Requirement", "STK-007")]
    public async Task A_new_version_applies_to_reservations_order_lines_and_replay_records_made_afterwards_only()
    {
        var w = await MedicalWorld.CreateAsync(fx, "config-applied");
        await w.BucketAsync(w.General, w.A01, 100);
        var before = await w.OrderAsync(w.General, "5");
        var earlier = await (await w.AllocateAsync(before)).ExpectAsync(HttpStatusCode.OK);
        var earlierRetention = await LatestReplayDaysAsync(w);

        // Version 2: reservations for 6 hours, a 45-day default shelf life, replay records kept 30 days (DEC-116).
        await (await w.Operator.PostJsonAsync("/api/v1/configuration/versions",
                new { settings = Settings(reservationHours: 6, minShelfLife: 45, retentionDays: 30), reason = "Shorter holds, fresher stock" }, "\"1\""))
            .ExpectAsync(HttpStatusCode.Created);

        var after = await w.OrderAsync(w.General, "5");
        var explicitZero = await w.OrderAsync(w.General, "5", minShelfLifeDays: 0);
        var later = await (await w.AllocateAsync(after)).ExpectAsync(HttpStatusCode.OK);

        Assert.Equal(24, Hours(earlier));                                // reserved before: 24 hours
        Assert.Equal(6, Hours(later));                                   // reserved after: the new 6 hours
        Assert.Equal(24, await w.ScalarAsync<int>("""
            SELECT round(extract(epoch FROM r.expires_at - r.created_at) / 3600)::int FROM ti.reservation r
            JOIN ti.outbound_order_line l ON l.id = r.order_line_id WHERE l.order_id = @o
            """, ("o", Guid.Parse(before))));                            // and the change did not touch it
        Assert.Equal(0, await MinShelfLifeAsync(w, before));             // created before: the old default
        Assert.Equal(45, await MinShelfLifeAsync(w, after));             // created after, none named: the new default
        Assert.Equal(0, await MinShelfLifeAsync(w, explicitZero));       // an explicit 0 stays 0
        Assert.Equal(7, earlierRetention);                               // replay record made before: 7 days
        Assert.Equal(30, await LatestReplayDaysAsync(w));                // made after: 30 days

        static int Hours(System.Text.Json.Nodes.JsonNode result)
        {
            var expires = DateTimeOffset.Parse((string)result["allocations"]!.AsArray()[0]!["expiresAt"]!, System.Globalization.CultureInfo.InvariantCulture);
            return (int)Math.Round((expires - DateTimeOffset.UtcNow).TotalHours);
        }
        static async Task<int> MinShelfLifeAsync(MedicalWorld w, string order) =>
            (int)(await w.GetAsync($"/api/v1/orders/{order}"))["lines"]!.AsArray()[0]!["minRemainingShelfLifeDays"]!;
        static Task<int> LatestReplayDaysAsync(MedicalWorld w) => w.ScalarAsync<int>(
            "SELECT round(extract(epoch FROM expires_at - created_at) / 86400)::int FROM ti.idempotency_record WHERE tenant_id = @t ORDER BY created_at DESC LIMIT 1",
            ("t", w.Tenant));
    }

    [Fact]
    [Trait("Requirement", "CFG-001")]
    [Trait("Requirement", "IAM-003")]
    [Trait("Requirement", "TEL-002")]
    public async Task Controls_the_database_fixes_cannot_be_changed_through_settings()
    {
        var tenant = await TenantProvisioning.ProvisionAsync(fx, "config-fixed");
        var admin = fx.Client(tenant.Admin, tenant.TenantId);
        foreach (var (settings, field) in new (object, string)[]
                 {
                     (Settings(approvalMinutes: 60), "settings.approvalExpiryMinutes"),
                     (Settings(skewSeconds: 120), "settings.telemetry.futureSkewSeconds"),
                     (Settings(staleSeconds: 600), "settings.telemetry.staleAfterSeconds"),
                     (Settings(intervalSeconds: 30), "settings.telemetry.readingIntervalSeconds"),
                 })
        {
            var problem = await (await admin.PostJsonAsync("/api/v1/configuration/versions", new { settings, reason = "try" }, "\"1\""))
                .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
            Assert.Contains(problem["errors"]!.AsArray(), e => (string?)e!["field"] == field);
        }
    }

    [Fact]
    [Trait("Requirement", "CFG-001")]
    [Trait("Requirement", "AUD-001")]
    public async Task Configuration_changes_are_new_versions_with_actor_and_reason()
    {
        var tenant = await TenantProvisioning.ProvisionAsync(fx, "config");
        var admin = fx.Client(tenant.Admin, tenant.TenantId);

        var defaults = await admin.GetAsync("/api/v1/configuration");
        var initial = await defaults.ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("\"1\"", defaults.ETag());
        Assert.Equal(24, (int)initial["settings"]!["reservationExpiryHours"]!);

        await (await admin.PostJsonAsync("/api/v1/configuration/versions", new { settings = Settings(), reason = "Shorter holds" }))
            .ExpectProblemAsync((HttpStatusCode)428, "PRECONDITION_REQUIRED");
        var created = await admin.PostJsonAsync("/api/v1/configuration/versions", new { settings = Settings(), reason = "Shorter holds" }, "\"1\"");
        var v2 = await created.ExpectAsync(HttpStatusCode.Created);
        Assert.Equal(2, (int)v2["version"]!);
        Assert.Equal(tenant.Admin, (string?)v2["createdBy"]);
        await (await admin.PostJsonAsync("/api/v1/configuration/versions", new { settings = Settings(6), reason = "stale" }, "\"1\""))
            .ExpectProblemAsync(HttpStatusCode.PreconditionFailed, "VERSION_CONFLICT");

        var current = await (await admin.GetAsync("/api/v1/configuration")).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(12, (int)current["settings"]!["reservationExpiryHours"]!);
        Assert.Equal("Shorter holds", (string?)current["reason"]);
        var versions = await (await admin.GetAsync("/api/v1/configuration/versions")).ExpectAsync(HttpStatusCode.OK);
        Assert.Single(versions["items"]!.AsArray());

        var audited = await TenantProvisioning.ScalarAsSuperuserAsync(fx,
            "SELECT actor_subject || '|' || reason FROM ti.audit_event WHERE tenant_id = @t AND event_type = 'ConfigurationVersionCreated'",
            ("t", tenant.TenantId));
        Assert.Equal($"{tenant.Admin}|Shorter holds", audited);
    }

    [Fact]
    [Trait("Requirement", "CFG-001")]
    [Trait("Requirement", "VALIDATION")]
    public async Task Invalid_or_incomplete_settings_are_rejected()
    {
        var tenant = await TenantProvisioning.ProvisionAsync(fx, "config-invalid");
        var admin = fx.Client(tenant.Admin, tenant.TenantId);

        var overReceipt = await admin.PostJsonAsync("/api/v1/configuration/versions", new { settings = Settings(overReceipt: 5), reason = "x" }, "\"1\"");
        var problem = await overReceipt.ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        Assert.Contains(problem["errors"]!.AsArray(), e => (string?)e!["field"] == "settings.overReceiptTolerancePercent");

        await (await admin.PostJsonAsync("/api/v1/configuration/versions", new { settings = new { reservationExpiryHours = 5 }, reason = "x" }, "\"1\""))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");

        // Reading configuration needs only catalog.read; changing it needs tenant.config.manage.
        await (await fx.Client(fx.Seed.A.Picker, fx.Seed.A.TenantId).GetAsync("/api/v1/configuration")).ExpectAsync(HttpStatusCode.OK);
        await (await fx.Client(fx.Seed.A.Picker, fx.Seed.A.TenantId).PostJsonAsync("/api/v1/configuration/versions",
                new { settings = Settings(), reason = "x" }, "\"1\""))
            .ExpectProblemAsync(HttpStatusCode.Forbidden, "FORBIDDEN");
    }
}
