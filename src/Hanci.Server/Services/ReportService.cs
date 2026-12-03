using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>Raporlar. Sadece ödenmiş (kapanmış) adisyonlar satış sayılır; birleştirilen/iptal adisyonlar hariçtir.</summary>
public sealed class ReportService(HanciDbContext db, SettingsService settings)
{
    private static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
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
        // Nakit bahşiş garsona verilene kadar kasadadır (verilince "Kasadan çıkış" yazılır).
        var cashTips = await db.Payments.AsNoTracking()
            .Where(p => p.CashSessionId == sessionId && p.Status == PaymentStatus.Valid && p.PaymentMethod!.Kind == PaymentKind.Cash)
            .SumAsync(p => p.TipAmount, ct);
        // Veresiye tahsilatı (nakit) kasaya girer.
        var cashCollections = -await db.CustomerTransactions.AsNoTracking()
            .Where(t => t.CashSessionId == sessionId && t.Type == CustomerTransactionType.Collection
                        && db.PaymentMethods.Any(m => m.Id == t.PaymentMethodId && m.Kind == PaymentKind.Cash))
            .SumAsync(t => t.Amount, ct);
        var expected = s.OpeningAmount + cashSales + cashIn - cashOut + cashTips + cashCollections;

        return new SessionSummaryDto(
            s.Id, s.User?.FullName ?? "", s.OpeningAmount, cashSales, cashIn, cashOut,
            expected, s.CountedCash, s.CountedCash is { } counted ? counted - expected : null,
            payments.OrderByDescending(p => p.Amount).Select(p => new AmountLine(p.Name, p.Count, p.Amount)).ToList(),
            cashTips, cashCollections);
    }

    /// <summary>İş gününün kasa giriş/çıkışları (gider defteri).</summary>
    public async Task<List<CashMovementDto>> MovementsAsync(Guid dayId, CancellationToken ct) =>
        await (from m in db.CashMovements.AsNoTracking()
               join s in db.CashSessions on m.CashSessionId equals s.Id
               join u in db.Users on m.UserId equals u.Id
               join t in db.Terminals on s.TerminalId equals t.Id
               where s.BusinessDayId == dayId
               orderby m.CreatedAt descending
               select new CashMovementDto(m.Id, (CashMovementTypeDto)m.Type, m.Amount, m.Reason, u.FullName, m.CreatedAt, t.Name))
            .ToListAsync(ct);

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

        // Bahşiş: hesabın garsonuna yazılır
        var tips = await db.Payments.AsNoTracking()
            .Where(p => p.Check!.BusinessDayId == dayId && p.Status == PaymentStatus.Valid && p.TipAmount > 0)
            .GroupBy(p => p.Check!.Waiter!.FullName)
            .Select(g => new AmountLine(g.Key, g.Count(), g.Sum(p => p.TipAmount))).ToListAsync(ct);

        var accountSales = await db.Payments.AsNoTracking()
            .Where(p => p.Check!.BusinessDayId == dayId && p.Check.Status == CheckStatus.Paid && p.Status == PaymentStatus.Valid
                        && p.PaymentMethod!.Kind == PaymentKind.OnAccount)
            .SumAsync(p => p.Amount, ct);
        var collections = -await db.CustomerTransactions.AsNoTracking()
            .Where(t => t.Type == CustomerTransactionType.Collection && db.CashSessions.Any(s => s.Id == t.CashSessionId && s.BusinessDayId == dayId))
            .SumAsync(t => t.Amount, ct);
        var points = await db.CustomerTransactions.AsNoTracking()
            .Where(t => t.Ledger == CustomerLedger.Points && db.Checks.Any(k => k.Id == t.CheckId && k.BusinessDayId == dayId))
            .GroupBy(t => t.Type).Select(g => new { g.Key, Amount = g.Sum(t => t.Amount) }).ToListAsync(ct);
        var earned = points.Where(p => p.Key is CustomerTransactionType.PointsEarned).Sum(p => p.Amount)
                     + points.Where(p => p.Key is CustomerTransactionType.Reversal).Sum(p => Math.Min(0, p.Amount));
        var spent = -points.Where(p => p.Key is CustomerTransactionType.PointsSpent).Sum(p => p.Amount);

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
            sessions,
            tips.OrderByDescending(t => t.Amount).ToList(), await MovementsAsync(dayId, ct),
            accountSales, collections, Math.Max(0, earned), spent);
    }

    // ── Personel raporu: satış, bahşiş, mesai, prim ───────────────

    private static (DateTimeOffset Start, DateTimeOffset End) LocalRange(DateOnly from, DateOnly to)
    {
        static DateTimeOffset At(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
        }
        return (At(from), At(to.AddDays(1)));
    }

    public async Task<StaffReportDto> StaffReportAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) (from, to) = (to, from);
        var percent = await settings.GetDecimalAsync(SettingKeys.StaffBonusPercent, ct);
        var checks = db.Checks.AsNoTracking().Where(c => c.Status == CheckStatus.Paid && c.BusinessDay!.Date >= from && c.BusinessDay.Date <= to);

        var sales = await checks.GroupBy(c => c.WaiterId)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Sales = g.Sum(c => c.Total) }).ToListAsync(ct);
        var tips = await db.Payments.AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Valid && p.TipAmount > 0 && p.Check!.BusinessDay!.Date >= from && p.Check.BusinessDay.Date <= to)
            .GroupBy(p => p.Check!.WaiterId).Select(g => new { UserId = g.Key, Tips = g.Sum(p => p.TipAmount) }).ToListAsync(ct);

        var (start, end) = LocalRange(from, to);
        var now = DateTimeOffset.UtcNow;
        var shifts = await db.StaffShifts.AsNoTracking().Include(s => s.User)
            .Where(s => s.StartedAt < end && (s.EndedAt == null || s.EndedAt > start))
            .OrderByDescending(s => s.StartedAt).ToListAsync(ct);
        double Hours(Domain.Entities.StaffShift s)
        {
            var a = s.StartedAt < start ? start : s.StartedAt;
            var b = s.EndedAt ?? now;
            if (b > end) b = end;
            return Math.Max(0, (b - a).TotalHours);
        }

        var names = await db.Users.AsNoTracking().ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var userIds = sales.Select(s => s.UserId).Union(tips.Select(t => t.UserId)).Union(shifts.Select(s => s.UserId)).Distinct();
        var lines = userIds.Select(id =>
        {
            var s = sales.FirstOrDefault(x => x.UserId == id);
            var amount = s?.Sales ?? 0;
            return new StaffReportLine(names.GetValueOrDefault(id, "?"), s?.Count ?? 0, amount,
                tips.FirstOrDefault(t => t.UserId == id)?.Tips ?? 0,
                Math.Round(shifts.Where(x => x.UserId == id).Sum(Hours), 2),
                Math.Round(amount * percent / 100m, 2));
        }).OrderByDescending(l => l.Sales).ThenBy(l => l.FullName, StringComparer.Create(Tr, true)).ToList();

        return new StaffReportDto(from, to, percent, lines,
            shifts.Take(500).Select(s => new ShiftDto(s.Id, s.User?.FullName ?? "?", s.StartedAt, s.EndedAt, Math.Round(Hours(s), 2))).ToList());
    }

    // ── Yoğunluk ve karşılaştırma ─────────────────────────────────

    public async Task<InsightReportDto> InsightAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) (from, to) = (to, from);
        var days = to.DayNumber - from.DayNumber + 1;
        var (pFrom, pTo) = (from.AddDays(-days), from.AddDays(-1));

        var rows = await db.Checks.AsNoTracking()
            .Where(c => c.Status == CheckStatus.Paid && c.BusinessDay!.Date >= pFrom && c.BusinessDay.Date <= to)
            .Select(c => new { c.BusinessDay!.Date, c.OpenedAt, c.Total, c.OrderType }).ToListAsync(ct);
        var current = rows.Where(r => r.Date >= from).ToList();
        var previous = rows.Where(r => r.Date <= pTo).ToList();

        var byHour = current.GroupBy(r => r.OpenedAt.ToLocalTime().Hour).OrderBy(g => g.Key)
            .Select(g => new AmountLine($"{g.Key:00}:00", g.Count(), g.Sum(r => r.Total))).ToList();
        var byWeekday = current.GroupBy(r => PriceSchedule.DayBit(r.Date.DayOfWeek)).OrderBy(g => g.Key)
            .Select(g => new AmountLine(Tr.DateTimeFormat.DayNames[(g.Key + 1) % 7], g.Count(), g.Sum(r => r.Total))).ToList();
        var byType = current.GroupBy(r => r.OrderType).OrderBy(g => g.Key)
            .Select(g => new AmountLine(g.Key switch { OrderType.DineIn => "Masa", OrderType.TakeAway => "Gel-al", _ => "Paket servis" },
                g.Count(), g.Sum(r => r.Total))).ToList();

        var sold = await db.CheckItems.AsNoTracking()
            .Where(i => i.Check!.Status == CheckStatus.Paid && i.Check.BusinessDay!.Date >= from && i.Check.BusinessDay.Date <= to
                        && i.Status != CheckItemStatus.Cancelled && !i.IsComplimentary)
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, Name = g.Max(i => i.ProductName), Quantity = g.Sum(i => i.Quantity), Amount = g.Sum(i => i.LineTotal) })
            .ToListAsync(ct);
        var active = await db.Products.AsNoTracking().Where(p => p.IsActive && p.DeletedAt == null)
            .Select(p => new { p.Id, p.Name }).ToListAsync(ct);
        var soldIds = sold.Select(s => s.ProductId).ToHashSet();
        var activeIds = active.Select(p => p.Id).ToHashSet();

        var least = sold.Where(s => activeIds.Contains(s.ProductId)).OrderBy(s => s.Quantity).ThenBy(s => s.Amount).Take(15)
            .Select(s => new AmountLine(s.Name ?? "", s.Quantity, s.Amount)).ToList();
        var never = active.Where(p => !soldIds.Contains(p.Id)).OrderBy(p => p.Name, StringComparer.Create(Tr, true))
            .Select(p => new AmountLine(p.Name, 0, 0)).ToList();

        decimal Avg(IEnumerable<decimal> totals) { var l = totals.ToList(); return l.Count == 0 ? 0 : Math.Round(l.Average(), 2); }
        return new InsightReportDto(from, to, byHour, byWeekday, least, never,
            current.Sum(r => r.Total), current.Count, previous.Sum(r => r.Total), previous.Count, byType,
            Avg(current.Select(r => r.Total)), Avg(previous.Select(r => r.Total)));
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
