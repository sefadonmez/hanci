using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>Raporlar. Sadece ödenmiş (kapanmış) adisyonlar satış sayılır; birleştirilen/iptal adisyonlar hariçtir.</summary>
public sealed class ReportService(HanciDbContext db)
{
    public async Task<SessionSummaryDto> SessionSummaryAsync(Guid sessionId, CancellationToken ct)
    {
        var s = await db.CashSessions.AsNoTracking().Include(x => x.User).Include(x => x.Movements)
            .FirstOrDefaultAsync(x => x.Id == sessionId, ct) ?? throw new NotFoundException("Kasa oturumu");

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.CashSessionId == sessionId && p.Status == PaymentStatus.Valid)
            .GroupBy(p => new { p.PaymentMethod!.Name, p.PaymentMethod.Kind })
            .Select(g => new { g.Key.Name, g.Key.Kind, Count = g.Count(), Amount = g.Sum(p => p.Amount) })
            .ToListAsync(ct);

        var cashSales = payments.Where(p => p.Kind == PaymentKind.Cash).Sum(p => p.Amount);
        var cashIn = s.Movements.Where(m => m.Type == CashMovementType.In).Sum(m => m.Amount);
        var cashOut = s.Movements.Where(m => m.Type == CashMovementType.Out).Sum(m => m.Amount);
        var expected = s.OpeningAmount + cashSales + cashIn - cashOut;

        return new SessionSummaryDto(
            s.Id, s.User?.FullName ?? "", s.OpeningAmount, cashSales, cashIn, cashOut,
            expected, s.CountedCash, s.CountedCash is { } counted ? counted - expected : null,
            payments.OrderByDescending(p => p.Amount).Select(p => new AmountLine(p.Name, p.Count, p.Amount)).ToList());
    }

    public async Task<DayReportDto> DayReportAsync(Guid dayId, CancellationToken ct)
    {
        var day = await db.BusinessDays.AsNoTracking().FirstOrDefaultAsync(d => d.Id == dayId, ct) ?? throw new NotFoundException("İş günü");
        var paidChecks = db.Checks.AsNoTracking().Where(c => c.BusinessDayId == dayId && c.Status == CheckStatus.Paid);
        var paidItems = db.CheckItems.AsNoTracking().Where(i => i.Check!.BusinessDayId == dayId && i.Check.Status == CheckStatus.Paid);

        var totals = await paidChecks.GroupBy(_ => 1).Select(g => new
        {
            Count = g.Count(),
            Guests = g.Sum(c => c.GuestCount),
            Gross = g.Sum(c => c.Subtotal),
            Discount = g.Sum(c => c.DiscountTotal),
            Service = g.Sum(c => c.ServiceChargeTotal),
            Cover = g.Sum(c => c.CoverChargeTotal),
            Net = g.Sum(c => c.Total),
        }).FirstOrDefaultAsync(ct);

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.Check!.BusinessDayId == dayId && p.Status == PaymentStatus.Valid)
            .GroupBy(p => p.PaymentMethod!.Name)
            .Select(g => new AmountLine(g.Key, g.Count(), g.Sum(p => p.Amount))).ToListAsync(ct);

        var sold = paidItems.Where(i => i.Status != CheckItemStatus.Cancelled && !i.IsComplimentary);

        var byCategory = await sold.GroupBy(i => i.Product!.Category!.Name)
            .Select(g => new AmountLine(g.Key, g.Sum(i => i.Quantity), g.Sum(i => i.LineTotal))).ToListAsync(ct);

        var topProducts = (await sold.GroupBy(i => i.ProductName)
            .Select(g => new { Name = g.Key, Quantity = g.Sum(i => i.Quantity), Amount = g.Sum(i => i.LineTotal) })
            .OrderByDescending(a => a.Amount).Take(20).ToListAsync(ct))
            .Select(a => new AmountLine(a.Name, a.Quantity, a.Amount)).ToList();

        var byWaiter = await paidChecks.GroupBy(c => c.Waiter!.FullName)
            .Select(g => new AmountLine(g.Key, g.Count(), g.Sum(c => c.Total))).ToListAsync(ct);

        // KDV dağılımı: indirim kalemlere oransal dağıtılmadan, kalem tutarları üzerinden (KDV dahil fiyat).
        var vat = await sold.GroupBy(i => i.VatRate)
            .Select(g => new { Rate = g.Key, Amount = g.Sum(i => i.LineTotal) }).ToListAsync(ct);
        var vatLines = vat.OrderBy(v => v.Rate)
            .Select(v => new AmountLine($"%{v.Rate:0.##} KDV", v.Rate, Math.Round(v.Amount * v.Rate / (100 + v.Rate), 2)))
            .ToList();

        var complimentary = await paidItems.Where(i => i.IsComplimentary && i.Status != CheckItemStatus.Cancelled)
            .Select(i => new { i.Quantity, Value = (i.UnitPrice + i.ModifiersTotal) * i.Quantity }).ToListAsync(ct);

        var cancelled = await db.CheckItems.AsNoTracking()
            .Where(i => i.Check!.BusinessDayId == dayId && i.Status == CheckItemStatus.Cancelled)
            .Select(i => new { i.Quantity, Value = (i.UnitPrice + i.ModifiersTotal) * i.Quantity }).ToListAsync(ct);

        var sessionIds = await db.CashSessions.AsNoTracking().Where(s => s.BusinessDayId == dayId)
            .OrderBy(s => s.OpenedAt).Select(s => s.Id).ToListAsync(ct);
        var sessions = new List<SessionSummaryDto>();
        foreach (var id in sessionIds) sessions.Add(await SessionSummaryAsync(id, ct));

        var count = totals?.Count ?? 0;
        var net = totals?.Net ?? 0;
        return new DayReportDto(
            day.Id, day.Date, day.OpenedAt, day.ClosedAt,
            count, totals?.Guests ?? 0, totals?.Gross ?? 0, totals?.Discount ?? 0, totals?.Service ?? 0, totals?.Cover ?? 0,
            net, count == 0 ? 0 : Math.Round(net / count, 2),
            payments.OrderByDescending(p => p.Amount).ToList(),
            byCategory.OrderByDescending(c => c.Amount).ToList(),
            topProducts,
            byWaiter.OrderByDescending(w => w.Amount).ToList(),
            vatLines,
            Math.Round(complimentary.Sum(c => c.Value), 2), (int)complimentary.Sum(c => c.Quantity),
            Math.Round(cancelled.Sum(c => c.Value), 2), (int)cancelled.Sum(c => c.Quantity),
            sessions);
    }

    public async Task<List<(Guid Id, DateOnly Date, DateTimeOffset? ClosedAt)>> ListDaysAsync(int take, CancellationToken ct) =>
        (await db.BusinessDays.AsNoTracking().OrderByDescending(d => d.OpenedAt).Take(take)
            .Select(d => new { d.Id, d.Date, d.ClosedAt }).ToListAsync(ct))
        .Select(d => (d.Id, d.Date, d.ClosedAt)).ToList();

    public async Task<DateRangeReportDto> RangeReportAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) (from, to) = (to, from);
        var checks = db.Checks.AsNoTracking().Where(c => c.Status == CheckStatus.Paid && c.BusinessDay!.Date >= from && c.BusinessDay.Date <= to);

        var byDay = await checks.GroupBy(c => c.BusinessDay!.Date)
            .Select(g => new { Date = g.Key, Count = g.Count(), Amount = g.Sum(c => c.Total) }).ToListAsync(ct);

        var top = await db.CheckItems.AsNoTracking()
            .Where(i => i.Check!.Status == CheckStatus.Paid && i.Check.BusinessDay!.Date >= from && i.Check.BusinessDay.Date <= to
                        && i.Status != CheckItemStatus.Cancelled && !i.IsComplimentary)
            .GroupBy(i => i.ProductName)
            .Select(g => new { Name = g.Key, Quantity = g.Sum(i => i.Quantity), Amount = g.Sum(i => i.LineTotal) })
            .OrderByDescending(a => a.Amount).Take(30).ToListAsync(ct);

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Valid && p.Check!.Status == CheckStatus.Paid
                        && p.Check.BusinessDay!.Date >= from && p.Check.BusinessDay.Date <= to)
            .GroupBy(p => p.PaymentMethod!.Name)
            .Select(g => new AmountLine(g.Key, g.Count(), g.Sum(p => p.Amount))).ToListAsync(ct);

        return new DateRangeReportDto(from, to, byDay.Sum(d => d.Amount), byDay.Sum(d => d.Count),
            byDay.OrderBy(d => d.Date).Select(d => new AmountLine(d.Date.ToString("dd.MM.yyyy"), d.Count, d.Amount)).ToList(),
            top.Select(a => new AmountLine(a.Name, a.Quantity, a.Amount)).ToList(), payments.OrderByDescending(p => p.Amount).ToList());
    }

    public async Task<List<AuditEntryDto>> AuditAsync(DateOnly from, DateOnly to, string? action, CancellationToken ct)
    {
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(from.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var q = db.AuditLogs.AsNoTracking().Where(a => a.At >= start && a.At < end);
        // Süzgeç: tek önek ("Check.ItemCancelled") veya "|" ile ayrılmış birden çok önek ("Product.|Category.").
        var prefixes = (action ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<Domain.Entities.AuditLog> logs;
        if (prefixes.Length <= 1)
        {
            if (prefixes.Length == 1) { var p = prefixes[0]; q = q.Where(a => a.Action.StartsWith(p)); }
            logs = await q.OrderByDescending(a => a.At).Take(2000).ToListAsync(ct);
        }
        else
        {
            logs = (await q.OrderByDescending(a => a.At).ToListAsync(ct))
                .Where(a => prefixes.Any(p => a.Action.StartsWith(p, StringComparison.Ordinal))).Take(2000).ToList();
        }
        var names = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return logs.Select(a => new AuditEntryDto(a.At, a.UserId is { } id ? names.GetValueOrDefault(id) : null, a.Action, a.DetailsJson)).ToList();
    }
}
