using System.Net;
using Npgsql;
using TrustedInventory.IntegrationTests.Organization;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Medical;

/// <summary>
/// Database guarantees of the recall and telemetry schema (migrations 0026 and 0027, DEC-076, DEC-077), proven by attempting impossible
/// states directly as the superuser. The M5 services reject the same states earlier with API errors.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class MedicalSchemaTests(ApiFixture fx)
{
    private const string Check = PostgresErrorCodes.CheckViolation;
    private const string Unique = PostgresErrorCodes.UniqueViolation;
    private const string AppendOnly = PostgresErrorCodes.InsufficientPrivilege;

    private static readonly string[] Tables =
    [
        "recall", "recall_item", "recall_outreach", "device", "device_credential", "device_zone_assignment", "telemetry_reading", "excursion",
        "excursion_bucket", "excursion_shipment_flag",
    ];

    private static readonly string[] AppendOnlyTables = ["recall_item", "recall_outreach", "telemetry_reading", "excursion_bucket", "excursion_shipment_flag"];

    [Fact]
    [Trait("Requirement", "DATA-08")]
    [Trait("Requirement", "TEN-001")]
    public async Task Recall_and_telemetry_tables_force_row_level_security_and_the_app_can_never_delete_them()
    {
        var unprotected = await ListAsync("""
            SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'ti' AND c.relname = ANY(@t) AND NOT (c.relrowsecurity AND c.relforcerowsecurity)
            """, ("t", Tables));
        Assert.Empty(unprotected);
        Assert.Empty(await ListAsync("SELECT t FROM unnest(@t) t WHERE has_table_privilege('ti_app', 'ti.' || t, 'DELETE')", ("t", Tables)));
        // History rows the application may add to but never change.
        Assert.Empty(await ListAsync("""
            SELECT t FROM unnest(@t) t WHERE has_table_privilege('ti_app', 'ti.' || t, 'UPDATE')
            """, ("t", AppendOnlyTables)));
    }

    [Fact]
    [Trait("Requirement", "DATA-08")]
    [Trait("Requirement", "EXC-006")]
    [Trait("Requirement", "EXC-007")]
    public async Task A_recall_closes_only_with_an_approval_and_its_items_and_outreach_are_append_only()
    {
        var w = await WorldAsync("schema-recall");
        var recall = (Guid)(await Scalar("""
            INSERT INTO ti.recall (tenant_id, product_id, all_lots, reason, effective_at, created_by, last_modified_by)
            VALUES (@t, @p, false, 'Supplier notice', now(), 'test', 'test') RETURNING id
            """, ("t", w.Tenant), ("p", w.Product)))!;
        await Expect(Check, "UPDATE ti.recall SET status = 'Closed' WHERE id = @r", ("r", recall));                          // no approval, closer or reason
        await Expect(Check, "UPDATE ti.recall SET status = 'Closed', closed_at = now(), closed_by = 'qa', closure_reason = 'done' WHERE id = @r",
            ("r", recall));                                                                                                  // approval required (EXC-007)

        await Expect(Check, Item("NULL"), ("t", w.Tenant), ("r", recall), ("p", w.Product));                 // a lot or a serial
        var item = (Guid)(await Scalar(Item("@l") + " RETURNING id", ("t", w.Tenant), ("r", recall), ("p", w.Product), ("l", w.Lot)))!;
        await Expect(Unique, Item("@l"), ("t", w.Tenant), ("r", recall), ("p", w.Product), ("l", w.Lot));   // named once per recall
        await Expect(AppendOnly, "UPDATE ti.recall_item SET lot_id = NULL WHERE id = @i", ("i", item));
        await Expect(AppendOnly, "DELETE FROM ti.recall_item WHERE id = @i", ("i", item));

        var outreach = (Guid)(await Scalar("""
            INSERT INTO ti.recall_outreach (tenant_id, recall_id, customer_id, status, created_by) VALUES (@t, @r, @c, 'Contacted', 'test') RETURNING id
            """, ("t", w.Tenant), ("r", recall), ("c", w.Customer)))!;
        await Expect(AppendOnly, "UPDATE ti.recall_outreach SET status = 'Completed' WHERE id = @o", ("o", outreach));         // a new row records progress
        await Expect(AppendOnly, "DELETE FROM ti.recall_outreach WHERE id = @o", ("o", outreach));
    }

    [Fact]
    [Trait("Requirement", "DATA-08")]
    [Trait("Requirement", "TEL-001")]
    [Trait("Requirement", "TEL-002")]
    public async Task Readings_are_unique_per_event_never_from_the_future_and_never_changed_and_a_device_watches_one_zone_at_a_time()
    {
        var w = await WorldAsync("schema-telemetry");
        var device = await DeviceAsync(w);
        await Exec("""
            INSERT INTO ti.device_zone_assignment (tenant_id, device_id, zone_id, effective_from, created_by) VALUES (@t, @d, @z, now() - interval '1 day', 'test')
            """, ("t", w.Tenant), ("d", device), ("z", w.Zone));
        await Expect(PostgresErrorCodes.ExclusionViolation, """
            INSERT INTO ti.device_zone_assignment (tenant_id, device_id, zone_id, effective_from, created_by) VALUES (@t, @d, @z, now(), 'test')
            """, ("t", w.Tenant), ("d", device), ("z", w.Other));                                                           // overlapping assignment
        await Expect(Check, """
            INSERT INTO ti.device_zone_assignment (tenant_id, device_id, zone_id, effective_from, effective_to, created_by)
            VALUES (@t, @d, @z, now() - interval '3 days', now() - interval '4 days', 'test')
            """, ("t", w.Tenant), ("d", device), ("z", w.Other));                                                           // ends before it starts

        await Expect(Check, Reading("e-future", "now() + interval '61 seconds'"), ("t", w.Tenant), ("d", device), ("z", w.Zone)); // TEL-002 skew
        var reading = (Guid)(await Scalar(Reading("e-1", "now()") + " RETURNING id", ("t", w.Tenant), ("d", device), ("z", w.Zone)))!;
        await Expect(Unique, Reading("e-1", "now()"), ("t", w.Tenant), ("d", device), ("z", w.Zone));                        // TEL-001 duplicate event
        await Expect(AppendOnly, "UPDATE ti.telemetry_reading SET temperature_c = 5 WHERE id = @r", ("r", reading));
        await Expect(AppendOnly, "DELETE FROM ti.telemetry_reading WHERE id = @r", ("r", reading));
    }

    [Fact]
    [Trait("Requirement", "DATA-08")]
    [Trait("Requirement", "TEL-003")]
    [Trait("Requirement", "TEL-005")]
    public async Task An_excursion_is_acknowledged_before_it_moves_on_resolves_only_with_an_approved_disposition_and_is_never_duplicated()
    {
        var w = await WorldAsync("schema-excursion");
        var device = await DeviceAsync(w);
        var reading = (Guid)(await Scalar(Reading("e-x", "now()") + " RETURNING id", ("t", w.Tenant), ("d", device), ("z", w.Zone)))!;
        var excursion = (Guid)(await Scalar(Excursion() + " RETURNING id", ("t", w.Tenant), ("z", w.Zone), ("d", device), ("s", w.Profile), ("r", reading)))!;
        await Expect(Unique, Excursion(), ("t", w.Tenant), ("z", w.Zone), ("d", device), ("s", w.Profile), ("r", reading)); // one open per zone and profile

        await Expect(Check, "UPDATE ti.excursion SET status = 'Acknowledged' WHERE id = @x", ("x", excursion));             // who acknowledged, when
        await Exec("UPDATE ti.excursion SET status = 'Acknowledged', acknowledged_by = 'qa', acknowledged_at = now() WHERE id = @x", ("x", excursion));
        await Expect(Check, "UPDATE ti.excursion SET status = 'Resolved', resolved_by = 'qa', resolved_at = now() WHERE id = @x", ("x", excursion));
        await Expect(Check, "UPDATE ti.excursion SET status = 'Resolved', disposition = 'Release', resolved_by = 'qa', resolved_at = now() WHERE id = @x",
            ("x", excursion));                                                                                               // approval required (TEL-005)

        var bucket = (Guid)(await Scalar("""
            INSERT INTO ti.stock_bucket (tenant_id, warehouse_id, bin_id, product_id, quality_status, received_at, on_hand_qty, created_by)
            VALUES (@t, @w, @b, @p, 'Hold', now(), 3, 'test') RETURNING id
            """, ("t", w.Tenant), ("w", w.Warehouse), ("b", w.Storage), ("p", w.Product)))!;
        await Expect(Check, "INSERT INTO ti.excursion_bucket (tenant_id, excursion_id, bucket_id, held_qty, created_by) VALUES (@t, @x, @b, 0, 'test')",
            ("t", w.Tenant), ("x", excursion), ("b", bucket));                                                              // a hold of nothing
        var held = (Guid)(await Scalar("""
            INSERT INTO ti.excursion_bucket (tenant_id, excursion_id, bucket_id, held_qty, created_by) VALUES (@t, @x, @b, 3, 'test') RETURNING id
            """, ("t", w.Tenant), ("x", excursion), ("b", bucket)))!;
        await Expect(AppendOnly, "UPDATE ti.excursion_bucket SET held_qty = 1 WHERE id = @h", ("h", held));
    }

    // ---------------------------------------------------------------------------------------------------------------

    private sealed record World(Guid Tenant, Guid Warehouse, Guid Zone, Guid Other, Guid Storage, Guid Product, Guid Lot, Guid Customer, Guid Profile);

    private async Task<World> WorldAsync(string label)
    {
        var tenant = await TenantProvisioning.ProvisionAsync(fx, label);
        var admin = fx.Client(tenant.Admin, tenant.TenantId);
        async Task<Guid> Create(string path, object body) =>
            Guid.Parse((string)(await (await admin.PostJsonAsync(path, body)).ExpectAsync(HttpStatusCode.Created))["id"]!);
        var warehouse = await Create("/api/v1/warehouses", new { code = "W1", name = "Main", timeZone = "UTC" });
        var zone = await Create("/api/v1/zones", new { warehouseId = warehouse, code = "Z1", name = "Ambient" });
        var other = await Create("/api/v1/zones", new { warehouseId = warehouse, code = "Z2", name = "Second" });
        var storage = await Create("/api/v1/bins", new { zoneId = zone, code = "A-01", kind = "Storage" });
        var unit = await Create("/api/v1/units", new { code = "EA", name = "Each" });
        var product = await Create("/api/v1/products", new { sku = "GEN", name = "GEN", handlingProfile = "General", trackingMode = "Lot", baseUomId = unit, basePrecision = 0 });
        var customer = await Create("/api/v1/partners", new { code = "CUS", name = "Customer", type = "Customer" });
        var lot = (Guid)(await Scalar("""
            INSERT INTO ti.lot (tenant_id, product_id, handling_profile, lot_number, created_by) VALUES (@t, @p, 'General', 'L-1', 'test') RETURNING id
            """, ("t", tenant.TenantId), ("p", product)))!;
        var policy = (Guid)(await Scalar("INSERT INTO ti.excursion_policy (tenant_id, name, created_by) VALUES (@t, 'Hold at once', 'test') RETURNING id",
            ("t", tenant.TenantId)))!;
        var profile = (Guid)(await Scalar("""
            INSERT INTO ti.storage_profile (tenant_id, name, min_c, max_c, excursion_policy_id, created_by) VALUES (@t, 'Cold', 2, 8, @e, 'test') RETURNING id
            """, ("t", tenant.TenantId), ("e", policy)))!;
        return new World(tenant.TenantId, warehouse, zone, other, storage, product, lot, customer, profile);
    }

    private async Task<Guid> DeviceAsync(World w) => (Guid)(await Scalar(
        "INSERT INTO ti.device (tenant_id, external_id, name, created_by) VALUES (@t, @x, 'Probe', 'test') RETURNING id",
        ("t", w.Tenant), ("x", $"DEV-{Guid.NewGuid():N}"[..20])))!;

    private static string Item(string lot) =>
        $"INSERT INTO ti.recall_item (tenant_id, recall_id, product_id, lot_id, serial_id, created_by) VALUES (@t, @r, @p, {lot}, NULL, 'test')";

    private static string Reading(string eventId, string observedAt) => $"""
        INSERT INTO ti.telemetry_reading (tenant_id, device_id, zone_id, external_event_id, observed_at, received_at, temperature_c, is_late)
        VALUES (@t, @d, @z, '{eventId}', {observedAt}, now(), 12, false)
        """;

    private static string Excursion() => """
        INSERT INTO ti.excursion (tenant_id, zone_id, device_id, storage_profile_id, trigger_reading_id, min_c, max_c, started_at, first_abnormal_c,
                                  last_abnormal_c, created_by, last_modified_by)
        VALUES (@t, @z, @d, @s, @r, 2, 8, now(), 12, 12, 'test', 'test')
        """;

    private async Task Expect(string sqlState, string sql, params (string Name, object Value)[] args)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(() => Scalar(sql, args));
        Assert.True(ex.SqlState == sqlState, $"Expected SQLSTATE {sqlState}, got {ex.SqlState}: {ex.MessageText}");
    }

    private async Task Exec(string sql, params (string Name, object Value)[] args) => await Scalar(sql, args);

    private async Task<object?> Scalar(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync();
    }

    private async Task<List<string>> ListAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(reader.GetString(0));
        return rows;
    }
}
