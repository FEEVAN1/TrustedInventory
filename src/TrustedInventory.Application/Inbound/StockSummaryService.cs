using Microsoft.EntityFrameworkCore;
using TrustedInventory.Application.Common;
using TrustedInventory.Application.Errors;
using TrustedInventory.Application.Persistence;
using TrustedInventory.Application.Security;
using TrustedInventory.Domain.Inbound;
using TrustedInventory.Domain.Security;

namespace TrustedInventory.Application.Inbound;

public sealed record StockSummaryTotalsDto(int ProductsInStock, int StockLines, int LotsInStock, int OnHoldLines, int ReservedLines, int ExpiringLots,
    int ExpiredLots);

public sealed record QualityCountDto(QualityStatus QualityStatus, int Lines);

public sealed record WarehouseStockDto(Guid WarehouseId, string Code, string Name, int Products, int Lines);

public sealed record ExpiryBandDto(string Band, int Lots);

public sealed record MovementDayDto(DateOnly Date, int Inbound, int Outbound, int Internal);

public sealed record MovementTypeCountDto(MovementType Type, int Movements);

public sealed record ProductActivityDto(Guid ProductId, string Sku, string Name, string UnitCode, int Movements, Quantity InQuantity, Quantity OutQuantity);

public sealed record StockSummaryDto(
    DateTimeOffset AsOf, int Days, DateTimeOffset From, string TimeZone, Guid? WarehouseId, StockSummaryTotalsDto Totals,
    IReadOnlyList<QualityCountDto> Quality, IReadOnlyList<WarehouseStockDto> Warehouses, IReadOnlyList<ExpiryBandDto> Expiry,
    IReadOnlyList<MovementDayDto> MovementsByDay, IReadOnlyList<MovementTypeCountDto> MovementTypes, IReadOnlyList<ProductActivityDto> TopProducts);

/// <summary>
/// getStockSummary (UI-DASHBOARD, DEC-121): what is in stock now and how the ledger moved over the last 7 to 90 days, for the
/// dashboard. Counts only: quantities of different products are never added together; a product's in and out quantities stay in its
/// base unit. Read-only, scoped to the warehouses the caller may read (stock.read), with lot expiry judged in each warehouse's time
/// zone (MED-003) and the window's calendar days in the requested zone.
/// </summary>
public sealed class StockSummaryService(ITenantUnitOfWork uow, ICallerAccessor callers)
{
    public const int DefaultDays = 30;
    public const int MinDays = 7;
    public const int MaxDays = 90;
    public const int TopProductCount = 8;
    public static readonly IReadOnlyList<string> ExpiryBands = ["Expired", "Within30Days", "Within90Days", "Later", "NoExpiry"];

    public Task<StockSummaryDto> GetAsync(Guid? warehouseId, int? days, string? timeZone, CancellationToken ct)
    {
        var caller = callers.Caller;
        var scope = caller.WarehouseFilter(Permissions.StockRead);
        var window = days ?? DefaultDays;
        if (window is < MinDays or > MaxDays)
            throw AppException.Validation("days", $"Use a whole number of days from {MinDays} to {MaxDays}.");
        var zoneId = string.IsNullOrEmpty(timeZone) ? "UTC" : timeZone;
        if (zoneId != "UTC" && !Validation.IsIanaTimeZone(zoneId))
            throw AppException.Validation("timeZone", "Use an IANA time zone such as Africa/Lagos.");
        if (warehouseId is { } w)
            caller.RequireWarehouse(Permissions.StockRead, w);
        // One list of warehouses (or all of them) scopes every query below.
        var all = warehouseId is null && scope is null;
        var ids = warehouseId is { } only ? [only] : scope?.ToArray() ?? [];

        return uow.ReadAsync(async (s, c) =>
        {
            var now = s.Now;
            var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            var firstDay = today.AddDays(1 - window);
            var from = LocalMidnightUtc(firstDay, zone);
            var end = LocalMidnightUtc(today.AddDays(1), zone);

            var lines = await s.Db.Database.SqlQuery<LineRow>($"""
                SELECT b.warehouse_id AS "WarehouseId", b.product_id AS "ProductId", b.lot_id AS "LotId", b.quality_status::text AS "Quality",
                       b.reserved_qty > 0 AS "Reserved", l.expiry_date AS "Expiry",
                       ({now} AT TIME ZONE w.timezone)::date AS "WarehouseToday"
                FROM ti.stock_bucket b
                JOIN ti.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id
                LEFT JOIN ti.lot l ON l.tenant_id = b.tenant_id AND l.id = b.lot_id
                WHERE b.on_hand_qty > 0 AND ({all} OR b.warehouse_id = ANY({ids}))
                """).ToListAsync(c);

            // A lot held in several warehouses takes its most urgent band.
            var lotBands = lines.Where(l => l.LotId is not null)
                .GroupBy(l => l.LotId!.Value)
                .Select(g => g.Min(l => Band(l.Expiry, l.WarehouseToday)))
                .ToList();
            var totals = new StockSummaryTotalsDto(
                lines.Select(l => l.ProductId).Distinct().Count(), lines.Count, lotBands.Count,
                lines.Count(l => l.Quality != nameof(QualityStatus.Available)), lines.Count(l => l.Reserved),
                lotBands.Count(b => b == 1), lotBands.Count(b => b == 0));
            var quality = Enum.GetValues<QualityStatus>()
                .Select(q => new QualityCountDto(q, lines.Count(l => l.Quality == q.ToString())))
                .ToList();
            var expiry = ExpiryBands.Select((band, i) => new ExpiryBandDto(band, lotBands.Count(b => b == i))).ToList();

            var warehouseIds = lines.Select(l => l.WarehouseId).Distinct().ToArray();
            var names = await s.Db.Database.SqlQuery<WarehouseRow>($"""
                SELECT id AS "Id", code AS "Code", name AS "Name" FROM ti.warehouse WHERE id = ANY({warehouseIds})
                """).ToDictionaryAsync(r => r.Id, c);
            var warehouses = lines.GroupBy(l => l.WarehouseId)
                .Select(g => new WarehouseStockDto(g.Key, names[g.Key].Code, names[g.Key].Name, g.Select(l => l.ProductId).Distinct().Count(), g.Count()))
                .OrderByDescending(x => x.Lines).ThenBy(x => x.Code, StringComparer.Ordinal)
                .ToList();

            // A movement is in scope when either of its locations is; inbound has no source, outbound no destination.
            // Grouped in the database (the ledger only grows): one row per local day, type, product and direction. The window's bounds
            // are computed here from the same zone, and PostgreSQL's zone database names the same IANA zones.
            var movements = await s.Db.Database.SqlQuery<MovementRow>($"""
                SELECT (m.occurred_at AT TIME ZONE {zoneId})::date AS "Day", m.movement_type::text AS "Type", m.product_id AS "ProductId",
                       m.source_bucket_id IS NOT NULL AS "HasSource", m.destination_bucket_id IS NOT NULL AS "HasDestination",
                       count(*)::int AS "Movements", sum(m.base_qty) AS "Quantity"
                FROM ti.stock_movement m
                LEFT JOIN ti.stock_bucket sb ON sb.tenant_id = m.tenant_id AND sb.id = m.source_bucket_id
                LEFT JOIN ti.stock_bucket db ON db.tenant_id = m.tenant_id AND db.id = m.destination_bucket_id
                WHERE m.occurred_at >= {from} AND m.occurred_at < {end}
                  AND ({all} OR sb.warehouse_id = ANY({ids}) OR db.warehouse_id = ANY({ids}))
                GROUP BY 1, 2, 3, 4, 5
                """).ToListAsync(c);

            var byDay = movements.ToLookup(m => m.Day);
            var perDay = Enumerable.Range(0, window).Select(i =>
            {
                var list = byDay[firstDay.AddDays(i)].ToList();
                return new MovementDayDto(firstDay.AddDays(i), list.Where(m => !m.HasSource).Sum(m => m.Movements),
                    list.Where(m => !m.HasDestination).Sum(m => m.Movements), list.Where(m => m.HasSource && m.HasDestination).Sum(m => m.Movements));
            }).ToList();
            var types = movements.GroupBy(m => Enum.Parse<MovementType>(m.Type))
                .Select(g => new MovementTypeCountDto(g.Key, g.Sum(m => m.Movements)))
                .OrderByDescending(t => t.Movements).ThenBy(t => t.Type.ToString(), StringComparer.Ordinal)
                .ToList();

            var top = movements.GroupBy(m => m.ProductId)
                .Select(g => (ProductId: g.Key, Count: g.Sum(m => m.Movements), In: g.Where(m => !m.HasSource).Sum(m => m.Quantity),
                    Out: g.Where(m => !m.HasDestination).Sum(m => m.Quantity)))
                .OrderByDescending(p => p.Count).ThenBy(p => p.ProductId)
                .Take(TopProductCount)
                .ToList();
            var topIds = top.Select(p => p.ProductId).ToArray();
            var products = await s.Db.Database.SqlQuery<ProductRow>($"""
                SELECT p.id AS "Id", p.sku AS "Sku", p.name AS "Name", u.code AS "UnitCode"
                FROM ti.product p JOIN ti.unit u ON u.tenant_id = p.tenant_id AND u.id = p.base_uom_id
                WHERE p.id = ANY({topIds})
                """).ToDictionaryAsync(r => r.Id, c);
            var topProducts = top.Select(p => new ProductActivityDto(p.ProductId, products[p.ProductId].Sku, products[p.ProductId].Name,
                products[p.ProductId].UnitCode, p.Count, Quantity.From(p.In), Quantity.From(p.Out))).ToList();

            return new StockSummaryDto(now, window, from, zoneId, warehouseId, totals, quality, warehouses, expiry, perDay, types, topProducts);
        }, ct);
    }

    /// <summary>0 Expired, 1 within 30 days, 2 within 90 days, 3 later, 4 no expiry date; expired means before the warehouse's today.</summary>
    private static int Band(DateOnly? expiry, DateOnly warehouseToday) => expiry switch
    {
        null => 4,
        { } e when ReceivingRules.IsExpired(e, warehouseToday) => 0,
        { } e when e <= warehouseToday.AddDays(30) => 1,
        { } e when e <= warehouseToday.AddDays(90) => 2,
        _ => 3,
    };

    private static DateTimeOffset LocalMidnightUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A midnight skipped by a clock change starts the day at the first valid local time.
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private sealed record LineRow(Guid WarehouseId, Guid ProductId, Guid? LotId, string Quality, bool Reserved, DateOnly? Expiry, DateOnly WarehouseToday);

    private sealed record WarehouseRow(Guid Id, string Code, string Name);

    private sealed record MovementRow(DateOnly Day, string Type, Guid ProductId, bool HasSource, bool HasDestination, int Movements, decimal Quantity);

    private sealed record ProductRow(Guid Id, string Sku, string Name, string UnitCode);
}
