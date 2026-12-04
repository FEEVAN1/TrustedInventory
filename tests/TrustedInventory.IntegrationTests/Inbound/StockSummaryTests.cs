using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TrustedInventory.IntegrationTests.Organization;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Inbound;

/// <summary>The dashboard summary (UI-DASHBOARD, DEC-121) through the API on real PostgreSQL: counts only, scoped and validated.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class StockSummaryTests(ApiFixture fx)
{
    [Fact]
    [Trait("Requirement", "UI-DASHBOARD")]
    [Trait("Requirement", "STK-004")]
    public async Task The_summary_counts_stock_and_ledger_movement_without_adding_quantities_of_different_products()
    {
        var w = await WorldAsync("dash-sum");
        var empty = await SummaryAsync(w, "");
        Assert.Equal(0, (int)empty["totals"]!["stockLines"]!);
        Assert.Equal(30, empty["movementsByDay"]!.AsArray().Count);
        Assert.Equal("UTC", (string?)empty["timeZone"]);

        // 12 of a quantity-tracked product, 40 of a lot expiring within 30 days in the warehouse's zone.
        var lagosToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Africa/Lagos")).DateTime);
        var receipt = await (await ReceiveAsync(w, new object[]
        {
            new { purchaseOrderLineId = w.GenLine, productId = w.General, quantity = "12", uomId = w.Each, targetBinId = w.Staging },
            new
            {
                purchaseOrderLineId = w.LotLine, productId = w.Lotted, quantity = "40", uomId = w.Each, targetBinId = w.Staging, lotNumber = "L-SOON",
                expirationDate = lagosToday.AddDays(10).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), supplierReference = "S-1",
            },
        })).ExpectAsync(HttpStatusCode.OK);
        var genLine = (string)receipt["lines"]![0]!["id"]!; // lines come back in the order sent
        // Put 5 away: an internal movement, the product's stock now in two lines.
        await (await PutawayAsync(w, new
        {
            receiptLineId = genLine, sourceBinId = w.Staging, targetBinId = w.Storage, quantity = "5", scannedProductId = w.General,
            reason = "Dashboard test",
        })).ExpectAsync(HttpStatusCode.OK);

        var s = await SummaryAsync(w, "?days=7&timeZone=Africa/Lagos");
        Assert.Equal(7, (int)s["days"]!);
        Assert.Equal("Africa/Lagos", (string?)s["timeZone"]);
        var totals = s["totals"]!;
        Assert.Equal([2, 3, 1, 0, 1, 0], new[]
        {
            (int)totals["productsInStock"]!, (int)totals["stockLines"]!, (int)totals["lotsInStock"]!, (int)totals["onHoldLines"]!,
            (int)totals["expiringLots"]!, (int)totals["expiredLots"]!,
        });
        Assert.Equal(3, (int)s["quality"]!.AsArray().Single(q => (string?)q!["qualityStatus"] == "Available")!["lines"]!);
        Assert.Equal(["Expired:0", "Within30Days:1", "Within90Days:0", "Later:0", "NoExpiry:0"],
            s["expiry"]!.AsArray().Select(e => $"{e!["band"]}:{e["lots"]}"));
        var warehouse = Assert.Single(s["warehouses"]!.AsArray())!;
        Assert.Equal(["W1", "2", "3"], new[] { (string)warehouse["code"]!, warehouse["products"]!.ToString(), warehouse["lines"]!.ToString() });

        // Today (the last day of the window): two receipts inbound, one putaway internal.
        var days = s["movementsByDay"]!.AsArray();
        Assert.Equal(7, days.Count);
        Assert.Equal(lagosToday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), (string?)days[^1]!["date"]);
        Assert.Equal([2, 0, 1], new[] { (int)days[^1]!["inbound"]!, (int)days[^1]!["outbound"]!, (int)days[^1]!["internal"]! });
        Assert.Equal(["Receipt:2", "Putaway:1"], s["movementTypes"]!.AsArray().Select(t => $"{t!["type"]}:{t["movements"]}"));
        // Per product, in its own base unit; never one total across products.
        var top = s["topProducts"]!.AsArray();
        Assert.Equal(["GEN:2:12:0:EA", "LOT:1:40:0:EA"], top.Select(p => $"{p!["sku"]}:{p["movements"]}:{p["inQuantity"]}:{p["outQuantity"]}:{p["unitCode"]}"));
        Assert.False(s.AsObject().ContainsKey("totalQuantity"));

        // A warehouse filter narrows everything; another warehouse holds nothing.
        var other = await Create(w, "/api/v1/warehouses", new { code = "W2", name = "Second", timeZone = "UTC" });
        var second = await SummaryAsync(w, $"?warehouseId={other}");
        Assert.Equal(0, (int)second["totals"]!["stockLines"]!);
        Assert.All(second["movementsByDay"]!.AsArray(), d => Assert.Equal(0, (int)d!["inbound"]! + (int)d["internal"]!));
    }

    [Fact]
    [Trait("Requirement", "UI-DASHBOARD")]
    public async Task The_window_and_the_time_zone_are_validated()
    {
        var w = await WorldAsync("dash-val");
        var days = await (await w.Client.GetAsync("/api/v1/stock/summary?days=6")).ExpectProblemAsync(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED");
        Assert.Equal("days", (string?)days["errors"]![0]!["field"]);
        var zone = await (await w.Client.GetAsync("/api/v1/stock/summary?timeZone=Mars/Olympus")).ExpectProblemAsync(HttpStatusCode.UnprocessableEntity,
            "VALIDATION_FAILED");
        Assert.Equal("timeZone", (string?)zone["errors"]![0]!["field"]);
    }

    // ---------------------------------------------------------------------------------------------------------------

    private sealed record World(HttpClient Client, string Warehouse, string Staging, string Storage, string Each, string General, string Lotted,
        string Order, string GenLine, string LotLine);

    private static async Task<string> Create(World w, string path, object body) => await Create(w.Client, path, body);

    private static async Task<string> Create(HttpClient client, string path, object body) =>
        (string)(await (await client.PostJsonAsync(path, body)).ExpectAsync(HttpStatusCode.Created))["id"]!;

    private async Task<World> WorldAsync(string label)
    {
        var tenant = await TenantProvisioning.ProvisionAsync(fx, label);
        var admin = fx.Client(tenant.Admin, tenant.TenantId);
        await TenantProvisioning.GrantSelfAsync(fx, tenant, "WarehouseManager");
        await TenantProvisioning.GrantSelfAsync(fx, tenant, "Receiver");
        var warehouse = await Create(admin, "/api/v1/warehouses", new { code = "W1", name = "Main", timeZone = "Africa/Lagos" });
        var zone = await Create(admin, "/api/v1/zones", new { warehouseId = warehouse, code = "AMB", name = "Ambient" });
        var staging = await Create(admin, "/api/v1/bins", new { zoneId = zone, code = "STG", kind = "Staging" });
        var storage = await Create(admin, "/api/v1/bins", new { zoneId = zone, code = "A-01", kind = "Storage" });
        var each = await Create(admin, "/api/v1/units", new { code = "EA", name = "Each" });
        object Product(string sku, string tracking) =>
            new { sku, name = sku, handlingProfile = "General", trackingMode = tracking, baseUomId = each, basePrecision = 0 };
        var general = await Create(admin, "/api/v1/products", Product("GEN", "Quantity"));
        var lotted = await Create(admin, "/api/v1/products", Product("LOT", "Lot"));
        var supplier = await Create(admin, "/api/v1/partners", new { code = "SUP", name = "Supplier", type = "Supplier" });
        var order = await (await admin.PostJsonAsync("/api/v1/purchase-orders", new
        {
            supplierId = supplier, warehouseId = warehouse, reference = "PO-D1",
            lines = new object[] { new { productId = general, quantity = "50", uomId = each }, new { productId = lotted, quantity = "100", uomId = each } },
        })).ExpectAsync(HttpStatusCode.Created);
        var orderId = (string)order["id"]!;
        await (await admin.PostEmptyAsync($"/api/v1/purchase-orders/{orderId}/approve", "\"1\"")).ExpectAsync(HttpStatusCode.OK);
        var lines = order["lines"]!.AsArray().Select(l => (string)l!["id"]!).ToList();
        return new World(admin, warehouse, staging, storage, each, general, lotted, orderId, lines[0], lines[1]);
    }

    private static async Task<JsonObject> SummaryAsync(World w, string query) =>
        await (await w.Client.GetAsync($"/api/v1/stock/summary{query}")).ExpectAsync(HttpStatusCode.OK);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static Task<HttpResponseMessage> ReceiveAsync(World w, object[] items) =>
        SendAsync(w, "/api/v1/inventory/receive", new { warehouseId = w.Warehouse, purchaseOrderId = w.Order, items });

    private static Task<HttpResponseMessage> PutawayAsync(World w, object body) => SendAsync(w, "/api/v1/putaway/confirm", body);

    private static Task<HttpResponseMessage> SendAsync(World w, string path, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Options), System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return w.Client.SendAsync(request);
    }
}
