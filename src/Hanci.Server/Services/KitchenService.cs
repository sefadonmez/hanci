using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Mutfak ekranı (KDS): hazırlama yerine düşen fişler kart olarak görünür. Aşçı "Hazır" deyince
/// fiş ekrandan kalkar ve siparişi alan garsonun ekranına bildirim gider.
/// Yazıcısı olan yerlerde fiş ayrıca basılmaya devam eder.
/// </summary>
public sealed class KitchenService(HanciDbContext db, CurrentUser user, AuditService audit, Notifier notifier)
{
    /// <summary>Hazırlanmış fişler bu kadar süre "son hazırlananlar" listesinde kalır (yanlışlıkla basılırsa geri alınsın).</summary>
    private static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(30);
    /// <summary>12 saatten eski bekleyen fiş gösterilmez (unutulmuş fişler ekranı doldurmasın).</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);

    public async Task<List<KitchenStationDto>> StationsAsync(CancellationToken ct) =>
        await db.PreparationStations.AsNoTracking().Where(s => s.IsActive && s.DeletedAt == null)
            .OrderBy(s => s.Name).Select(s => new KitchenStationDto(s.Id, s.Name)).ToListAsync(ct);

    /// <summary>Bekleyen (ready=false) veya son hazırlanan (ready=true) fişler. stations boşsa tüm yerler.</summary>
    public async Task<List<KitchenTicketDto>> TicketsAsync(IReadOnlyCollection<Guid> stations, bool ready, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var q = db.KitchenTickets.AsNoTracking()
            .Include(t => t.Lines).ThenInclude(l => l.CheckItem)
            .Include(t => t.Station)
            .Include(t => t.CreatedBy)
            .Include(t => t.Check!).ThenInclude(c => c.Table)
            .AsSplitQuery()
            .Where(t => t.CreatedAt > now - MaxAge);
        if (stations.Count > 0) q = q.Where(t => stations.Contains(t.StationId));
        q = ready
            ? q.Where(t => t.ReadyAt != null && t.ReadyAt > now - RecentWindow).OrderByDescending(t => t.ReadyAt)
            : q.Where(t => t.ReadyAt == null).OrderBy(t => t.CreatedAt);
        var tickets = await q.Take(100).ToListAsync(ct);

        // İptaller, ekrandaki asıl fişin üzerinde gösterilir (aynı adisyonun fişleri birlikte değerlendirilir)
        var checkIds = tickets.Select(t => t.CheckId).Distinct().ToList();
        var related = await db.KitchenTickets.AsNoTracking().Include(t => t.Lines).ThenInclude(l => l.CheckItem)
            .Where(t => checkIds.Contains(t.CheckId) && t.CreatedAt > now - MaxAge).ToListAsync(ct);
        var (cancelledByLine, hidden) = KitchenCancelMatch.Match(related.Select(t => new KdsTicket(t.Id, t.StationId, t.Type == TicketType.Cancel, t.CreatedAt, t.ReadyAt,
            t.Lines.Select(l => new KdsLine(l.Id, l.CheckItem?.SourceItemId ?? l.CheckItemId, l.Text, l.Quantity)).ToList())).ToList());

        return tickets.Where(t => !hidden.Contains(t.Id)).Select(t => new KitchenTicketDto(
            t.Id, t.StationId, t.Station?.Name ?? "", t.Check?.CheckNo ?? 0, Place(t.Check),
            t.Check?.Table is null ? t.Check?.CustomerName : null,
            t.CreatedBy?.FullName ?? "", t.Type == TicketType.Cancel, t.CreatedAt, t.ReadyAt,
            t.Lines.Select(l =>
            {
                var cancelled = t.Type == TicketType.New ? cancelledByLine.GetValueOrDefault(l.Id) : 0;
                var whole = t.Type == TicketType.New && (l.CheckItem?.Status == CheckItemStatus.Cancelled || cancelled >= l.Quantity);
                return new KitchenLineDto(l.Quantity, l.Text, whole, whole ? 0 : cancelled);
            }).ToList(),
            t.Check?.Note)).ToList();
    }

    private static string Place(Domain.Entities.Check? c) => c is null ? "" : c.Table is { } table ? $"Masa {table.Name}" : c.OrderType switch
    {
        OrderType.TakeAway => "Gel-Al",
        OrderType.Delivery => "Paket",
        _ => "",
    };

    /// <summary>"Hazır": fiş ekrandan kalkar, garsona bildirim gider. İptal fişi sadece "görüldü" olarak kapanır.</summary>
    public async Task ReadyAsync(Guid ticketId, CancellationToken ct)
    {
        var t = await db.KitchenTickets.Include(x => x.Check!).ThenInclude(c => c.Table).Include(x => x.Station)
            .FirstOrDefaultAsync(x => x.Id == ticketId, ct) ?? throw new NotFoundException("Fiş");
        if (t.ReadyAt is not null) return;
        t.ReadyAt = DateTimeOffset.UtcNow;
        t.ReadyById = user.Id;
        audit.Log("Kitchen.Ready", "KitchenTicket", t.Id, new { t.Check?.CheckNo, Station = t.Station?.Name });
        await db.SaveChangesAsync(ct);
        await notifier.KitchenChangedAsync();
        if (t.Type == TicketType.New && t.Check is { } check)
            await notifier.OrderReadyAsync(new OrderReadyDto(t.Id, check.Id, check.CheckNo, Place(check), t.Station?.Name ?? "", check.WaiterId));
    }

    /// <summary>Yanlışlıkla "Hazır" denilen fişi ekrana geri getirir.</summary>
    public async Task RecallAsync(Guid ticketId, CancellationToken ct)
    {
        var t = await db.KitchenTickets.FirstOrDefaultAsync(x => x.Id == ticketId, ct) ?? throw new NotFoundException("Fiş");
        if (t.ReadyAt is null) return;
        t.ReadyAt = null;
        t.ReadyById = null;
        audit.Log("Kitchen.Recalled", "KitchenTicket", t.Id);
        await db.SaveChangesAsync(ct);
        await notifier.KitchenChangedAsync();
    }
}

public sealed record KdsLine(Guid LineId, Guid Family, string Text, decimal Quantity);
public sealed record KdsTicket(Guid Id, Guid StationId, bool IsCancel, DateTimeOffset CreatedAt, DateTimeOffset? ReadyAt, IReadOnlyList<KdsLine> Lines);

/// <summary>
/// İptal fişlerini asıl sipariş fişleriyle eşleştirir (veritabanından bağımsız; birim testlenir).
/// Aile: kalem bölünse de (kısmi iptal, aktarma) ilk kalemin kimliği. Aynı hazırlama yeri, önce aynı metin aranır.
/// İptal, asıl fiş hâlâ hazırlanırken geldiyse (henüz "Hazır" denmemiş veya iptalden sonra denmiş) ayrı kart gösterilmez:
/// iptal asıl fişin üzerinde görünür. Yemek iptalden önce hazırlanmışsa İPTAL FİŞİ kartı ekranda kalır.
/// </summary>
public static class KitchenCancelMatch
{
    public static (Dictionary<Guid, decimal> CancelledByLine, HashSet<Guid> HiddenCancelTickets) Match(IReadOnlyList<KdsTicket> tickets)
    {
        var cancelled = new Dictionary<Guid, decimal>();
        var hidden = new HashSet<Guid>();
        var originals = tickets.Where(t => !t.IsCancel).OrderBy(t => t.CreatedAt)
            .SelectMany(t => t.Lines.Select(l => (Ticket: t, Line: l))).ToList();
        var left = originals.ToDictionary(o => o.Line.LineId, o => o.Line.Quantity);

        foreach (var cancel in tickets.Where(t => t.IsCancel).OrderBy(t => t.CreatedAt))
        {
            var shownOnOriginal = cancel.Lines.Count > 0;
            foreach (var line in cancel.Lines)
            {
                var need = line.Quantity;
                var candidates = originals.Where(o => o.Line.Family == line.Family && o.Ticket.StationId == cancel.StationId
                    && o.Ticket.CreatedAt <= cancel.CreatedAt).ToList();
                // Önce aynı metinli satır (paketin aynı parçası), yoksa aynı ailenin herhangi bir satırı
                foreach (var o in candidates.Where(o => o.Line.Text == line.Text).Concat(candidates.Where(o => o.Line.Text != line.Text)))
                {
                    if (need <= 0) break;
                    var take = Math.Min(need, left[o.Line.LineId]);
                    if (take <= 0) continue;
                    left[o.Line.LineId] -= take;
                    cancelled[o.Line.LineId] = cancelled.GetValueOrDefault(o.Line.LineId) + take;
                    need -= take;
                    if (o.Ticket.ReadyAt is { } ready && ready <= cancel.CreatedAt) shownOnOriginal = false;
                }
                if (need > 0) shownOnOriginal = false;
            }
            if (shownOnOriginal) hidden.Add(cancel.Id);
        }
        return (cancelled, hidden);
    }
}
