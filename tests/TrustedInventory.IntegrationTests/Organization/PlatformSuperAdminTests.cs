using System.Net;
using TrustedInventory.IntegrationTests.Billing;
using TrustedInventory.IntegrationTests.Support;

namespace TrustedInventory.IntegrationTests.Organization;

/// <summary>Platform Super Admin (DEC-119): operations and billing in one account, never workspace data, two-person rules kept.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class PlatformSuperAdminTests(ApiFixture fx)
{
    private static readonly string[] CoreOnly = ["core_inventory"];

    [Fact]
    [Trait("Requirement", "SAS-003")]
    [Trait("Requirement", "SOD-8")]
    [Trait("Requirement", "SAS-004")]
    public async Task A_super_admin_runs_operations_and_billing_but_reads_no_workspace_data()
    {
        var super = fx.Client(SeedData.PlatformSuperAdmin, tenantId: null);

        // Operations: workspaces, health and alerts.
        await (await super.GetAsync("/platform/v1/tenants?limit=5")).ExpectAsync(HttpStatusCode.OK);
        await (await super.GetAsync("/platform/v1/alerts?limit=5")).ExpectAsync(HttpStatusCode.OK);
        // Billing: the plan catalog and the billing consoles.
        var draft = await (await super.PostJsonAsync("/platform/v1/plan-versions", new
        {
            planCode = "sa-" + Guid.NewGuid().ToString("N")[..12], name = "Super admin draft", features = CoreOnly,
            limits = new { active_seats = 1, active_warehouses = 1, active_skus = 1, active_devices = 0, attachment_bytes = 1 },
            trialDays = 0, reason = "DEC-119 check",
        })).ExpectAsync(HttpStatusCode.Created);
        Assert.Equal("Draft", (string?)draft["status"]);
        await (await super.GetAsync("/platform/v1/billing/reconciliation-tasks?limit=5")).ExpectAsync(HttpStatusCode.OK);

        // Never workspace data: a workspace route refuses the Super Admin, who is no member (SOD-8).
        var inTenant = fx.Client(SeedData.PlatformSuperAdmin, fx.Seed.A.TenantId);
        Assert.True((await inTenant.GetAsync("/api/v1/warehouses")).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);
        Assert.True((await inTenant.GetAsync("/api/v1/products")).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound);

        // Without MFA, nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await fx.Client(SeedData.PlatformSuperAdmin, tenantId: null, mfa: false).GetAsync("/platform/v1/tenants?limit=5")).StatusCode);
    }

    [Fact]
    [Trait("Requirement", "BIL-008")]
    [Trait("Requirement", "SOD-8")]
    public async Task A_super_admin_cannot_approve_complimentary_access_they_requested()
    {
        const string Root = "/platform/v1/billing/complimentary-access";
        var tenant = await TenantProvisioning.SignUpAsync(fx, "sa-comp");
        var price = await CheckoutTests.PublishedPriceAsync(fx, 2500);
        var plan = (Guid)(await TenantProvisioning.ScalarAsSuperuserAsync(fx, "SELECT plan_version_id FROM cp.price_version WHERE id = @p", ("p", price)))!;
        var super = fx.Client(SeedData.PlatformSuperAdmin, tenantId: null);

        var grant = await (await super.PostJsonAsync(Root, new
        {
            tenantId = tenant.TenantId, planVersionId = plan, expiresAt = DateTimeOffset.UtcNow.AddDays(30), reason = "Pilot partner",
        })).ExpectAsync(HttpStatusCode.Created);
        var id = (string)grant["id"]!;
        await (await super.PostJsonAsync($"{Root}/{id}/approve", new { reason = "self" }, "\"1\"")).ExpectProblemAsync(HttpStatusCode.Conflict, "APPROVAL_SELF");
        await (await fx.Client(SeedData.PlatformBilling, tenantId: null).PostJsonAsync($"{Root}/{id}/approve", new { reason = "Checked" }, "\"1\""))
            .ExpectAsync(HttpStatusCode.OK);
    }
}
