using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Billing;

/// <summary>Platform plan catalog (ENT-001, ENT-002, BIL-001, DEC-062) through /platform/v1 on real PostgreSQL.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class CatalogTests(ApiFixture fx)
{
    private static object Limits(long each) => new
    {
        active_seats = each, active_warehouses = each, active_skus = each, active_devices = 0L, attachment_bytes = each * 1000,
    };

    private static string Code() => "cat-" + Guid.NewGuid().ToString("N")[..12];

    private HttpClient Billing() => fx.Client(SeedData.PlatformBilling, tenantId: null);

    private static object Plan(string code) => new
    {
        planCode = code, name = "Catalog test plan", features = new[] { "core_inventory", "service_api" }, limits = Limits(5), trialDays = 14,
        reason = "catalog test",
    };

    private static object Price(string currency = "XTS", long amount = 2500) => new
    {
        amount = new { currency, minorUnits = amount, exponent = 2 }, interval = "Month", activeFrom = DateTimeOffset.UtcNow.AddMinutes(-1),
        reason = "catalog test",
    };

    [Fact]
    [Trait("Requirement", "ENT-001")]
    [Trait("Requirement", "ENT-002")]
    [Trait("Requirement", "BIL-001")]
    public async Task A_draft_gets_prices_then_publishes_and_is_frozen_with_every_change_recorded()
    {
        var client = Billing();
        var code = Code();
        var created = await client.PostJsonAsync("/platform/v1/plan-versions", Plan(code));
        var draft = await created.ExpectAsync(HttpStatusCode.Created);
        Assert.Equal("Draft", (string?)draft["status"]);
        Assert.Equal(1, (int)draft["version"]!);
        Assert.Equal("\"1\"", created.ETag());
        var id = (string)draft["id"]!;

        // Not public while a draft; the second version of the same code is numbered 2.
        Assert.DoesNotContain(await PublicPlanIdsAsync(), x => x == id);
        var second = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(code))).ExpectAsync(HttpStatusCode.Created);
        Assert.Equal(2, (int)second["version"]!);

        // Publishing needs a price; a price needs the current revision.
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/publish", new { reason = "go" }, "\"1\""))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        var priced = await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/price-versions", Price(), "\"1\"");
        var price = await priced.ExpectAsync(HttpStatusCode.Created);
        Assert.Equal("\"2\"", priced.ETag());
        Assert.Equal(2500L, (long)price["amount"]!["minorUnits"]!);
        Assert.Equal("XTS", (string?)price["amount"]!["currency"]);
        Assert.False((bool)price["displayApproved"]!);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/price-versions", Price(), "\"1\""))
            .ExpectProblemAsync(HttpStatusCode.PreconditionFailed, "VERSION_CONFLICT");

        var published = await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/publish", new { reason = "go" }, "\"2\""))
            .ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("Published", (string?)published["status"]);
        Assert.Contains(await PublicPlanIdsAsync(), x => x == id);

        // Frozen: no new price, no second publish (ENT-001).
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/price-versions", Price(), "\"3\""))
            .ExpectProblemAsync(HttpStatusCode.Conflict, "INVALID_STATE");
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/publish", new { reason = "again" }, "\"3\""))
            .ExpectProblemAsync(HttpStatusCode.Conflict, "INVALID_STATE");

        await using var conn = new NpgsqlConnection(fx.SuperuserConnection);
        await conn.OpenAsync();
        await using var events = new NpgsqlCommand("""
            SELECT string_agg(action::text, ',' ORDER BY occurred_at, action) FROM cp.catalog_event WHERE plan_version_id = @id
            """, conn);
        events.Parameters.AddWithValue("id", Guid.Parse(id));
        Assert.Equal("PlanVersionCreated,PriceVersionCreated,PlanVersionPublished", (string?)await events.ExecuteScalarAsync());
        await using var actor = new NpgsqlCommand("SELECT DISTINCT actor_subject FROM cp.catalog_event WHERE plan_version_id = @id", conn);
        actor.Parameters.AddWithValue("id", Guid.Parse(id));
        Assert.Equal(SeedData.PlatformBilling, (string?)await actor.ExecuteScalarAsync());
    }

    [Fact]
    [Trait("Requirement", "ENT-001")]
    [Trait("Requirement", "BIL-001")]
    public async Task Changing_a_published_plans_prices_publishes_the_next_version_and_leaves_the_old_one_to_its_subscribers()
    {
        var client = Billing();
        var draft = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).ExpectAsync(HttpStatusCode.Created);
        var v1 = (string)draft["id"]!;
        object Priced(string interval, long amount) => new
        {
            amount = new { currency = "NGN", minorUnits = amount, exponent = 2 }, interval, activeFrom = DateTimeOffset.UtcNow.AddMinutes(-1), reason = "set",
        };
        object Reprice(params (string Interval, long Amount)[] prices) => new
        {
            prices = prices.Select(p => new { amount = new { currency = "NGN", minorUnits = p.Amount, exponent = 2 }, interval = p.Interval }).ToArray(),
            reason = "New prices for 2027",
        };
        var path = $"/platform/v1/plan-versions/{v1}/reprice";

        // A draft is priced the usual way, not repriced.
        await (await client.PostJsonAsync(path, Reprice(("Month", 300000)), "\"1\"")).ExpectProblemAsync(HttpStatusCode.Conflict, "INVALID_STATE");
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{v1}/price-versions", Priced("Month", 250000), "\"1\"")).ExpectAsync(HttpStatusCode.Created);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{v1}/price-versions", Priced("Year", 2500000), "\"2\"")).ExpectAsync(HttpStatusCode.Created);
        var published = await (await client.PostJsonAsync($"/platform/v1/plan-versions/{v1}/publish", new { reason = "go" }, "\"3\""))
            .ExpectAsync(HttpStatusCode.OK);

        // Preconditions, validation and permission.
        await (await client.PostJsonAsync(path, Reprice(("Month", 300000)))).ExpectProblemAsync((HttpStatusCode)428, "PRECONDITION_REQUIRED");
        await (await client.PostJsonAsync(path, Reprice(("Month", 300000)), "\"3\"")).ExpectProblemAsync(HttpStatusCode.PreconditionFailed, "VERSION_CONFLICT");
        await (await client.PostJsonAsync(path, Reprice(("Month", 300000), ("Month", 310000)), "\"4\""))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        await (await client.PostJsonAsync(path, Reprice(("Month", -5)), "\"4\"")).ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        await (await fx.Client(SeedData.PlatformAdmin, tenantId: null).PostJsonAsync(path, Reprice(("Month", 300000)), "\"4\""))
            .ExpectProblemAsync(HttpStatusCode.Forbidden, "FORBIDDEN");

        // Only the monthly price changes: the next version is published with it and keeps the yearly price.
        var response = await client.PostJsonAsync(path, Reprice(("Month", 300000)), "\"4\"");
        var v2 = await response.ExpectAsync(HttpStatusCode.Created);
        Assert.Equal($"/platform/v1/plan-versions/{v2["id"]}", response.Headers.Location?.OriginalString);
        Assert.Equal("Published", (string?)v2["status"]);
        Assert.Equal((int)published["version"]! + 1, (int)v2["version"]!);
        foreach (var field in new[] { "planCode", "name", "features", "limits", "trialDays" })
            Assert.True(JsonNode.DeepEquals(published[field], v2[field]), $"{field} differs");
        var prices = v2["prices"]!.AsArray().ToDictionary(p => (string)p!["interval"]!, p => p!);
        Assert.Equal(300000L, (long)prices["Month"]["amount"]!["minorUnits"]!);
        Assert.Equal(2500000L, (long)prices["Year"]["amount"]!["minorUnits"]!);
        Assert.All(prices.Values, p => Assert.True((bool)p["displayApproved"]!));

        // The plans page offers the new version only; the old one keeps its prices for the workspaces subscribed to it (ENT-001).
        var listed = await PublicPlanIdsAsync();
        Assert.Contains((string)v2["id"]!, listed);
        Assert.DoesNotContain(v1, listed);
        var old = await (await client.GetAsync($"/platform/v1/plan-versions?planCode={published["planCode"]}&limit=10")).ExpectAsync(HttpStatusCode.OK);
        var v1Now = old["items"]!.AsArray().Single(p => (string)p!["id"]! == v1)!;
        Assert.True(JsonNode.DeepEquals(published["prices"], v1Now["prices"]));

        // The superseded version cannot be repriced again; the catalog records the change with its reason.
        await (await client.PostJsonAsync(path, Reprice(("Year", 2600000)), "\"4\"")).ExpectProblemAsync(HttpStatusCode.Conflict, "INVALID_STATE");
        await using var conn = new NpgsqlConnection(fx.ControlConnection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT string_agg(action::text, ',' ORDER BY occurred_at, action) FROM cp.catalog_event WHERE plan_version_id = @id AND reason = 'New prices for 2027'
            """, conn);
        cmd.Parameters.AddWithValue("id", Guid.Parse((string)v2["id"]!));
        Assert.Equal("PlanVersionCreated,PriceVersionCreated,PriceVersionCreated,PlanVersionPublished", (string?)await cmd.ExecuteScalarAsync());
    }

    [Fact]
    [Trait("Requirement", "ENT-001")]
    [Trait("Requirement", "ONB-001")]
    public async Task Only_the_newest_published_version_of_a_plan_is_listed_and_offered()
    {
        var client = Billing();
        var code = Code();
        async Task<string> PublishAsync()
        {
            var draft = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(code))).ExpectAsync(HttpStatusCode.Created);
            var id = (string)draft["id"]!;
            await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/price-versions", Price(), "\"1\"")).ExpectAsync(HttpStatusCode.Created);
            await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/publish", new { reason = "go" }, "\"2\"")).ExpectAsync(HttpStatusCode.OK);
            return id;
        }

        var v1 = await PublishAsync();
        Assert.Contains(v1, await PublicPlanIdsAsync());

        // A draft v2 changes nothing; publishing it supersedes v1 on the plans page (DEC-118).
        var draft2 = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(code))).ExpectAsync(HttpStatusCode.Created);
        Assert.Contains(v1, await PublicPlanIdsAsync());
        var id2 = (string)draft2["id"]!;
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id2}/price-versions", Price(), "\"1\"")).ExpectAsync(HttpStatusCode.Created);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id2}/publish", new { reason = "new price" }, "\"2\"")).ExpectAsync(HttpStatusCode.OK);
        var listed = await PublicPlanIdsAsync();
        Assert.Contains(id2, listed);
        Assert.DoesNotContain(v1, listed);

        // A new signup cannot choose the superseded version, even by its id.
        var signup = new HttpRequestMessage(HttpMethod.Post, "/api/v1/saas/signup")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                businessName = "Synthetic Superseded", requestedSlug = $"sup-{Guid.NewGuid():N}"[..20], billingCountry = "NG", planVersionId = v1,
                termsVersion = "terms-2026-11", privacyVersion = "privacy-2026-11",
            }),
        };
        signup.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var problem = await (await fx.Client($"user-superseded-{Guid.NewGuid():N}", tenantId: null).SendAsync(signup))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        Assert.Contains(problem["errors"]!.AsArray(), e => (string?)e!["field"] == "planVersionId");
    }

    [Fact]
    [Trait("Requirement", "ENT-001")]
    public async Task A_published_plan_can_be_renamed_while_every_contracted_term_stays_frozen()
    {
        var client = Billing();
        var draft = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).ExpectAsync(HttpStatusCode.Created);
        var id = Guid.Parse((string)draft["id"]!);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/price-versions", Price(), "\"1\"")).ExpectAsync(HttpStatusCode.Created);
        var published = await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/publish", new { reason = "go" }, "\"2\""))
            .ExpectAsync(HttpStatusCode.OK);

        // Preconditions, a reason and a real name are required; operations staff cannot rename (DEC-117).
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/rename", new { name = "Personal", reason = "D09 names" }))
            .ExpectProblemAsync((HttpStatusCode)428, "PRECONDITION_REQUIRED");
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/rename", new { name = "Personal", reason = "D09 names" }, "\"2\""))
            .ExpectProblemAsync(HttpStatusCode.PreconditionFailed, "VERSION_CONFLICT");
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/rename", new { name = " ", reason = "D09 names" }, "\"3\""))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        await (await fx.Client(SeedData.PlatformAdmin, tenantId: null).PostJsonAsync($"/platform/v1/plan-versions/{id}/rename",
                new { name = "Personal", reason = "D09 names" }, "\"3\""))
            .ExpectProblemAsync(HttpStatusCode.Forbidden, "FORBIDDEN");

        var renamed = await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/rename", new { name = "  Personal  ", reason = "D09 names" }, "\"3\"");
        var plan = await renamed.ExpectAsync(HttpStatusCode.OK);
        Assert.Equal("\"4\"", renamed.ETag());
        Assert.Equal("Personal", (string?)plan["name"]);
        Assert.Equal("Published", (string?)plan["status"]);
        foreach (var field in new[] { "planCode", "version", "features", "limits", "trialDays", "publishedAt", "prices" })
            Assert.True(JsonNode.DeepEquals(published[field], plan[field]), $"{field} changed on rename");
        Assert.Contains((string)plan["id"]!, await PublicPlanIdsAsync());

        // The catalog records who renamed it, why, and from what.
        await using var conn = new NpgsqlConnection(fx.ControlConnection);
        await conn.OpenAsync();
        await using (var cmd = new NpgsqlCommand("""
            SELECT actor_subject || '|' || reason || '|' || (detail->>'from') || '|' || (detail->>'to') FROM cp.catalog_event
            WHERE plan_version_id = @id AND action = 'PlanVersionRenamed'
            """, conn))
        {
            cmd.Parameters.AddWithValue("id", id);
            Assert.Equal($"{SeedData.PlatformBilling}|D09 names|{(string)draft["name"]!}|Personal", (string?)await cmd.ExecuteScalarAsync());
        }

        // The guard lets nothing else through, not even alongside a rename.
        foreach (var sql in new[]
                 {
                     "UPDATE cp.plan_version SET display_name = 'Other', revision = revision + 1, trial_days = trial_days + 1 WHERE id = @id",
                     "UPDATE cp.plan_version SET display_name = 'Other', revision = revision + 1, features = ARRAY['core_inventory','telemetry'] WHERE id = @id",
                     "UPDATE cp.plan_version SET display_name = 'Other', revision = revision + 1, is_public = false WHERE id = @id",
                     "DELETE FROM cp.plan_version WHERE id = @id",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        }
    }

    [Fact]
    [Trait("Requirement", "ENT-001")]
    public async Task Catalog_evidence_is_append_only_and_a_published_plan_rejects_direct_edits()
    {
        var client = Billing();
        var draft = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).ExpectAsync(HttpStatusCode.Created);
        var id = Guid.Parse((string)draft["id"]!);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/price-versions", Price(), "\"1\"")).ExpectAsync(HttpStatusCode.Created);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{id}/publish", new { reason = "go" }, "\"2\"")).ExpectAsync(HttpStatusCode.OK);

        await using var conn = new NpgsqlConnection(fx.ControlConnection);
        await conn.OpenAsync();
        foreach (var sql in new[]
                 {
                     "UPDATE cp.catalog_event SET reason = 'rewritten' WHERE plan_version_id = @id",
                     "UPDATE cp.plan_version SET display_name = 'renamed' WHERE id = @id",
                     "UPDATE cp.plan_version SET revision = revision + 1 WHERE id = @id",
                 })
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("id", id);
            await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        }
        await using var delete = new NpgsqlCommand("DELETE FROM cp.catalog_event WHERE plan_version_id = @id", conn);
        delete.Parameters.AddWithValue("id", id);
        await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
    }

    [Theory]
    [Trait("Requirement", "BIL-001")]
    [InlineData("USD", 2500L)]
    [InlineData("EUR", 2500L)]
    [InlineData("NGN", 0L)]
    [InlineData("XTS", 0L)]
    public async Task Only_positive_NGN_or_test_currency_prices_are_accepted(string currency, long amount)
    {
        var client = Billing();
        var draft = await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).ExpectAsync(HttpStatusCode.Created);
        await (await client.PostJsonAsync($"/platform/v1/plan-versions/{draft["id"]}/price-versions", Price(currency, amount), "\"1\""))
            .ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
    }

    [Fact]
    [Trait("Requirement", "ENT-002")]
    public async Task Plans_must_use_catalog_feature_and_quota_keys_with_every_limit_set()
    {
        var client = Billing();
        var bad = new object[]
        {
            new { planCode = Code(), name = "x", features = new[] { "teleportation" }, limits = Limits(1), trialDays = 14, reason = "r" },
            new { planCode = Code(), name = "x", features = new[] { "core_inventory" }, limits = new { active_seats = 1 }, trialDays = 14, reason = "r" },
            new { planCode = Code(), name = "x", features = new[] { "core_inventory" }, limits = Limits(-1), trialDays = 14, reason = "r" },
            new { planCode = "Bad_Code", name = "x", features = new[] { "core_inventory" }, limits = Limits(1), trialDays = 14, reason = "r" },
            new { planCode = Code(), name = "x", features = new[] { "core_inventory" }, limits = Limits(1), trialDays = 91, reason = "r" },
            new { planCode = Code(), name = "x", features = new[] { "core_inventory" }, limits = Limits(1), trialDays = 14, reason = " " },
        };
        foreach (var body in bad)
        {
            var response = await client.PostJsonAsync("/platform/v1/plan-versions", body);
            Assert.True(response.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest,
                $"{System.Text.Json.JsonSerializer.Serialize(body)} → {(int)response.StatusCode}");
        }
    }

    [Fact]
    [Trait("Requirement", "SAS-004")]
    [Trait("Requirement", "ENT-001")]
    public async Task Platform_operations_can_view_but_not_change_the_catalog_and_tenant_users_reach_neither()
    {
        var operations = fx.Client(SeedData.PlatformAdmin, tenantId: null);
        var list = await (await operations.GetAsync("/platform/v1/plan-versions?status=Draft")).ExpectAsync(HttpStatusCode.OK);
        Assert.All(list["items"]!.AsArray(), p => Assert.Equal("Draft", (string?)p!["status"]));
        await (await operations.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).ExpectAsync(HttpStatusCode.Forbidden);

        var tenantAdmin = fx.Client(fx.Seed.A.Admin, tenantId: null);
        Assert.Equal(HttpStatusCode.Forbidden, (await tenantAdmin.GetAsync("/platform/v1/plan-versions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tenantAdmin.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).StatusCode);
        // Platform routes need MFA like the rest of the console (DEC-026).
        var noMfa = fx.Client(SeedData.PlatformBilling, tenantId: null, mfa: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await noMfa.PostJsonAsync("/platform/v1/plan-versions", Plan(Code()))).StatusCode);
    }

    [Fact]
    [Trait("Requirement", "ENT-001")]
    public async Task Listing_filters_by_plan_code_and_pages_with_a_cursor_bound_to_the_filter()
    {
        var client = Billing();
        var code = Code();
        var ids = new List<string>();
        for (var i = 0; i < 3; i++)
            ids.Add((string)(await (await client.PostJsonAsync("/platform/v1/plan-versions", Plan(code))).ExpectAsync(HttpStatusCode.Created))["id"]!);

        var first = await (await client.GetAsync($"/platform/v1/plan-versions?planCode={code}&limit=2")).ExpectAsync(HttpStatusCode.OK);
        var cursor = (string)first["nextCursor"]!;
        var second = await (await client.GetAsync($"/platform/v1/plan-versions?planCode={code}&limit=2&cursor={Uri.EscapeDataString(cursor)}"))
            .ExpectAsync(HttpStatusCode.OK);
        var seen = first["items"]!.AsArray().Concat(second["items"]!.AsArray()).Select(p => (string)p!["id"]!).ToList();
        Assert.Equal(ids.AsEnumerable().Reverse(), seen);
        Assert.Null((string?)second["nextCursor"]);
        Assert.Equal([3, 2, 1], first["items"]!.AsArray().Concat(second["items"]!.AsArray()).Select(p => (int)p!["version"]!));

        await (await client.GetAsync($"/platform/v1/plan-versions?planCode={Code()}&cursor={Uri.EscapeDataString(cursor)}"))
            .ExpectProblemAsync(HttpStatusCode.BadRequest, "INVALID_CURSOR");
    }

    private async Task<List<string>> PublicPlanIdsAsync()
    {
        var ids = new List<string>();
        string? cursor = null;
        do
        {
            var page = await (await fx.Anonymous().GetAsync("/api/v1/saas/plans?limit=200" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))))
                .ExpectAsync(HttpStatusCode.OK);
            ids.AddRange(page["items"]!.AsArray().Select(p => (string)p!["id"]!));
            cursor = (string?)page["nextCursor"];
        }
        while (cursor is not null);
        return ids;
    }
}
