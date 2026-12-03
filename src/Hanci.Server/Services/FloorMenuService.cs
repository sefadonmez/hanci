using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>Garson ekranlarının okuduğu salon planı ve menü.</summary>
public sealed class FloorMenuService(HanciDbContext db)
{
    /// <summary>Saatli fiyat listeleri (happy hour). Sunucu fiyatı bununla seçer; istemci aynı listeyle gösterir.</summary>
    public static async Task<List<PriceScheduleDto>> SchedulesAsync(HanciDbContext db, CancellationToken ct) =>
        (await db.PriceLists.AsNoTracking()
            .Where(p => p.IsActive && p.DeletedAt == null && !p.IsDefault && p.ActiveFrom != null && p.ActiveTo != null)
            .OrderBy(p => p.Name).ToListAsync(ct))
        .Select(p => new PriceScheduleDto(p.Id, p.Name, p.ActiveFrom!.Value, p.ActiveTo!.Value, p.ActiveDays)).ToList();
    public async Task<List<AreaDto>> GetFloorAsync(CancellationToken ct)
    {
        var areas = await db.Areas.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToListAsync(ct);
        var tables = await db.Tables.AsNoTracking().Where(t => t.IsActive).ToListAsync(ct);
        var open = await db.Checks.AsNoTracking()
            .Where(c => c.Status == CheckStatus.Open && c.TableId != null)
            .Select(c => new { c.Id, c.TableId, c.Total, Waiter = c.Waiter!.FullName, c.OpenedAt, c.GuestCount, c.BillPrintedAt })
            .ToDictionaryAsync(c => c.TableId!.Value, ct);

        // Yaklaşan rezervasyonlar: 3 saat içinde başlayacak veya şu an süren (masa üstünde gösterilir)
        var now = DateTimeOffset.UtcNow;
        var reservations = (await db.Reservations.AsNoTracking()
                .Where(r => r.TableId != null && r.Status == ReservationStatus.Booked && r.At < now.AddHours(3) && r.At > now.AddHours(-4))
                .OrderBy(r => r.At).ToListAsync(ct))
            .Where(r => r.At.AddMinutes(r.DurationMinutes) > now)
            .GroupBy(r => r.TableId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        static string Describe(Domain.Entities.Reservation r) => $"🕒 {r.At.ToLocalTime():HH:mm} {r.CustomerName} ({r.GuestCount})";

        return areas.Select(a => new AreaDto(a.Id, a.Name, a.SortOrder,
            tables.Where(t => t.AreaId == a.Id)
                .OrderBy(t => t.Name.Length).ThenBy(t => t.Name) // "2" "10"dan önce gelsin
                .Select(t =>
                {
                    var c = open.GetValueOrDefault(t.Id);
                    var state = c is null ? TableStateDto.Free : c.BillPrintedAt is null ? TableStateDto.Occupied : TableStateDto.BillRequested;
                    return new TableDto(t.Id, t.AreaId, t.Name, t.Capacity, t.PosX, t.PosY, t.Width, t.Height, (TableShapeDto)t.Shape,
                        state, c?.Id, c?.Total, c?.Waiter, c?.OpenedAt, c?.GuestCount,
                        reservations.TryGetValue(t.Id, out var r) ? Describe(r) : null);
                }).ToList())).ToList();
    }

    public async Task<MenuDto> GetMenuAsync(CancellationToken ct)
    {
        var defaultList = await db.PriceLists.AsNoTracking().Where(p => p.IsDefault).Select(p => p.Id).FirstOrDefaultAsync(ct);
        var categories = await db.Categories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.ParentId, c.Name, c.Color, c.SortOrder)).ToListAsync(ct);

        var products = await db.Products.AsNoTracking().Where(p => p.IsActive && p.Category!.IsActive)
            .Include(p => p.Portions.Where(x => x.IsActive)).ThenInclude(x => x.Prices)
            .Include(p => p.ModifierGroups)
            .AsSplitQuery()
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Name)
            .ToListAsync(ct);

        var groups = await db.ModifierGroups.AsNoTracking().Where(g => g.IsActive)
            .Include(g => g.Modifiers.Where(m => m.IsActive).OrderBy(m => m.SortOrder))
            .ToListAsync(ct);

        return new MenuDto(defaultList, categories,
            products.Select(p => new ProductDto(p.Id, p.CategoryId, p.Name, p.Description, p.ImagePath, p.IsSoldOut, p.SortOrder,
                p.Portions.OrderBy(x => x.SortOrder).Select(x => new PortionDto(x.Id, x.Name,
                    x.Prices.ToDictionary(pr => pr.PriceListId, pr => pr.Price))).ToList(),
                p.ModifierGroups.OrderBy(g => g.SortOrder).Select(g => g.ModifierGroupId).ToList())).ToList(),
            groups.Select(g => new ModifierGroupDto(g.Id, g.Name, g.MinSelect, g.MaxSelect,
                g.Modifiers.Select(m => new ModifierDto(m.Id, m.Name, m.PriceDelta)).ToList())).ToList(),
            await SchedulesAsync(db, ct));
    }

    public async Task<List<AdminPaymentMethod>> GetPaymentMethodsAsync(CancellationToken ct) =>
        await db.PaymentMethods.AsNoTracking().Where(m => m.IsActive).OrderBy(m => m.SortOrder)
            .Select(m => new AdminPaymentMethod(m.Id, m.Name, (PaymentKindDto)m.Kind, m.SortOrder, m.IsActive)).ToListAsync(ct);
}
