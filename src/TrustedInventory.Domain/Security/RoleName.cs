namespace TrustedInventory.Domain.Security;

/// <summary>Roles are named permission bundles (docs/permissions.md). Values match ti.role_name.</summary>
public enum RoleName
{
    PlatformAdministrator,
    TenantAdministrator,
    WarehouseManager,
    Receiver,
    Picker,
    Dispatcher,
    QaOfficer,
    InventoryApprover,
    Auditor,
    TelemetryIntegration,
    TenantOwner,
    BillingAdministrator,
    PlatformBilling,
}

public static class RoleBundles
{
    private static readonly Dictionary<RoleName, string[]> Bundles = new()
    {
        [RoleName.PlatformAdministrator] = [Permissions.PlatformTenantsManage, Permissions.PlatformHealthRead],
        [RoleName.TenantAdministrator] =
        [
            Permissions.TenantMembersManage, Permissions.TenantConfigManage, Permissions.CatalogManage,
            Permissions.CatalogRead, Permissions.WarehousesManage, Permissions.DevicesManage, Permissions.StockRead,
        ],
        [RoleName.WarehouseManager] =
        [
            Permissions.CatalogRead, Permissions.StockRead, Permissions.PurchaseOrdersCreate,
            Permissions.PurchaseOrdersApprove, Permissions.OrdersCreate, Permissions.OrdersAllocate,
            Permissions.TransfersManage, Permissions.CountsPerform, Permissions.CountsManage,
            Permissions.AdjustmentsRequest, Permissions.AdjustmentsPost, Permissions.ReturnsManage,
            Permissions.ApprovalsRequest, Permissions.TasksManage, Permissions.AlertsRead,
            Permissions.AlertsAcknowledge, Permissions.QualityHold,
        ],
        [RoleName.Receiver] =
        [
            Permissions.CatalogRead, Permissions.StockRead, Permissions.ReceiptsPost, Permissions.PutawayConfirm,
            Permissions.ReturnsManage, Permissions.CountsPerform,
        ],
        [RoleName.Picker] = [Permissions.CatalogRead, Permissions.StockRead, Permissions.PicksConfirm],
        [RoleName.Dispatcher] = [Permissions.CatalogRead, Permissions.StockRead, Permissions.DispatchPost],
        [RoleName.QaOfficer] =
        [
            Permissions.CatalogRead, Permissions.StockRead, Permissions.ApprovalsRequest,
            Permissions.ApprovalsSignQuality, Permissions.QualityRelease, Permissions.QualityHold,
            Permissions.ReturnsInspect, Permissions.RecallsManage, Permissions.RecallsClose,
            Permissions.AlertsRead, Permissions.AlertsAcknowledge,
        ],
        [RoleName.InventoryApprover] =
            [Permissions.CatalogRead, Permissions.StockRead, Permissions.ApprovalsSignInventory],
        [RoleName.Auditor] =
            [Permissions.CatalogRead, Permissions.StockRead, Permissions.AuditRead, Permissions.ExportsCreate, Permissions.AlertsRead],
        [RoleName.TelemetryIntegration] = [Permissions.TelemetryIngest],
        // Granted only by signup or an accepted ownership transfer (DEC-036, SOD-5); completed below with every other workspace
        // permission except quality sign-off (DEC-119).
        [RoleName.TenantOwner] =
        [
            Permissions.BillingRead, Permissions.BillingManage, Permissions.SubscriptionCancel,
            Permissions.TenantOwnershipTransfer, Permissions.TenantClose, Permissions.BillingDelegate, Permissions.ExportsCreate,
        ],
        // Billing only; no inventory permission implied (ONB-006).
        [RoleName.BillingAdministrator] = [Permissions.BillingRead, Permissions.BillingManage],
        [RoleName.PlatformBilling] = [Permissions.PlatformBillingManage, Permissions.PlatformHealthRead],
    };

    /// <summary>
    /// Quality sign-off stays with a QaOfficer granted by a different administrator (SOD-3), so medical QA is independent even of the
    /// workspace owner (DEC-119).
    /// </summary>
    public static readonly IReadOnlySet<string> QualitySignOff = new HashSet<string>(StringComparer.Ordinal)
    {
        Permissions.ApprovalsSignQuality, Permissions.QualityRelease,
    };

    static RoleBundles()
    {
        // The workspace owner is the workspace's super admin: every workspace role's permissions, less quality sign-off (DEC-119).
        RoleName[] workspaceRoles =
        [
            RoleName.TenantAdministrator, RoleName.WarehouseManager, RoleName.Receiver, RoleName.Picker, RoleName.Dispatcher,
            RoleName.QaOfficer, RoleName.InventoryApprover, RoleName.Auditor, RoleName.BillingAdministrator,
        ];
        Bundles[RoleName.TenantOwner] = Bundles[RoleName.TenantOwner]
            .Concat(workspaceRoles.SelectMany(r => Bundles[r]))
            .Where(p => !QualitySignOff.Contains(p))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static IReadOnlyList<string> PermissionsOf(RoleName role) => Bundles[role];
}
