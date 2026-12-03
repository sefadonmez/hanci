using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>İş günü, kasa oturumları, kasa giriş/çıkış ve gün sonu.</summary>
public sealed class CashService(
    HanciDbContext db, CurrentUser user, AuthService auth, AuditService audit,
    KeyedLock locks, Notifier notifier, ReportService reports, TimeProvider time)
{
    private static readonly Guid DayLockKey = new("00000000-0000-0000-0000-00000000da11");

    public Task<BusinessDay?> GetOpenDayAsync(CancellationToken ct) =>
        db.BusinessDays.FirstOrDefaultAsync(d => d.Status == BusinessDayStatus.Open, ct);

    /// <summary>Açık gün yoksa açar: ilk masa açıldığında gün kendiliğinden başlar, kimse beklemez.</summary>
    public async Task<BusinessDay> GetOrOpenDayAsync(CancellationToken ct)
    {
        if (await GetOpenDayAsync(ct) is { } open) return open;
        using var _ = await locks.AcquireAsync(DayLockKey, ct);
        if (await GetOpenDayAsync(ct) is { } opened) return opened;

        var now = time.GetLocalNow();
        var day = new BusinessDay { Date = DateOnly.FromDateTime(now.DateTime), OpenedById = user.Id, OpenedAt = now.ToUniversalTime() };
        db.BusinessDays.Add(day);
        audit.Log("Day.Opened", nameof(BusinessDay), day.Id, new { day.Date });
        await db.SaveChangesAsync(ct);
        await notifier.DayChangedAsync();
        return day;
    }

    /// <summary>Gün içindeki sıradaki adisyon numarası. Tek SQL komutuyla artırılır: aynı anda iki masa açılsa da numara çakışmaz.</summary>
    public async Task<int> NextCheckNoAsync(Guid dayId, CancellationToken ct) =>
        await db.Database.SqlQuery<int>(
            $"UPDATE business_days SET last_check_no = last_check_no + 1 WHERE id = {dayId} RETURNING last_check_no AS \"Value\"")
            .AsAsyncEnumerable().SingleAsync(ct);

    public async Task<CashSession> GetSessionForPaymentAsync(CancellationToken ct)
    {
        var day = await GetOpenDayAsync(ct) ?? throw new BusinessException("Açık iş günü yok.");
        var terminalId = user.TerminalId;
        var sessions = await db.CashSessions.Where(s => s.BusinessDayId == day.Id && s.ClosedAt == null).ToListAsync(ct);

        // Önce bu cihazın kasası; yoksa ve tek bir açık kasa varsa ona yazılır (örn. garsonun el terminali).
        return sessions.FirstOrDefault(s => s.TerminalId == terminalId)
            ?? (sessions.Count == 1 ? sessions[0] : null)
            ?? throw new BusinessException(sessions.Count == 0
                ? "Açık kasa yok. Ödeme almadan önce Kasa ekranından kasayı açın."
                : "Bu cihazda kasa açık değil. Ödemeyi kasadan alın veya bu cihazda kasa açın.");
    }

    public async Task<DayStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var day = await GetOpenDayAsync(ct);
        if (day is null) return new DayStatusDto(null, null, null, null, 0);

        var terminalId = user.TerminalId;
        var session = await db.CashSessions.Include(s => s.User)
            .FirstOrDefaultAsync(s => s.BusinessDayId == day.Id && s.TerminalId == terminalId && s.ClosedAt == null, ct);
        var openChecks = await db.Checks.CountAsync(c => c.BusinessDayId == day.Id && c.Status == CheckStatus.Open, ct);
        return new DayStatusDto(day.Id, day.Date, day.OpenedAt, session is null ? null : ToDto(session), openChecks);
    }

    private static CashSessionDto ToDto(CashSession s) =>
        new(s.Id, s.User?.FullName ?? "", s.OpeningAmount, s.OpenedAt, s.ClosedAt, s.ExpectedCash, s.CountedCash);

    public async Task<CashSessionDto> OpenSessionAsync(OpenSessionRequest request, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.TakePayment, null, ct);
        if (request.OpeningAmount < 0) throw new BusinessException("Açılış tutarı negatif olamaz.");
        var terminalId = user.RequireTerminal();
        var day = await GetOrOpenDayAsync(ct);

        var session = new CashSession { BusinessDayId = day.Id, TerminalId = terminalId, UserId = user.Id, OpeningAmount = request.OpeningAmount };
        db.CashSessions.Add(session);
        audit.Log("Cash.SessionOpened", nameof(CashSession), session.Id, new { request.OpeningAmount });
        await db.SaveChangesAsync(ct);
        await notifier.DayChangedAsync();
        await db.Entry(session).Reference(s => s.User).LoadAsync(ct);
        return ToDto(session);
    }

    private async Task<CashSession> MySessionAsync(CancellationToken ct)
    {
        var terminalId = user.RequireTerminal();
        return await db.CashSessions.Include(s => s.User).FirstOrDefaultAsync(s => s.TerminalId == terminalId && s.ClosedAt == null, ct)
            ?? throw new BusinessException("Bu cihazda açık kasa yok.");
    }

    public async Task AddMovementAsync(CashMovementRequest request, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.CashInOut, null, ct);
        if (request.Amount <= 0) throw new BusinessException("Tutar 0'dan büyük olmalı.");
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new BusinessException("Açıklama yazılmalı (örn. \"Ekmekçiye ödeme\").");
        var session = await MySessionAsync(ct);

        var movement = new CashMovement
        {
            CashSessionId = session.Id,
            Type = (CashMovementType)request.Type,
            Amount = request.Amount,
            Reason = request.Reason.Trim(),
            UserId = user.Id,
        };
        db.CashMovements.Add(movement);
        audit.Log(request.Type == CashMovementTypeDto.In ? "Cash.In" : "Cash.Out", nameof(CashSession), session.Id, new { request.Amount, request.Reason });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Çekmeceyi elle açma (para bozdurma vb.). İşlem kaydına yazılır.</summary>
    public async Task OpenDrawerAsync(Printing.ReceiptPrinter receipts, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.CashInOut, null, ct);
        var terminalId = user.RequireTerminal();
        try
        {
            await receipts.OpenDrawerAsync(terminalId, ct);
        }
        catch (IOException ex)
        {
            throw new BusinessException($"Çekmece açılamadı: {ex.Message}");
        }
        audit.Log("Cash.DrawerOpened", nameof(CashSession), null);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Açık iş gününün kasa giriş/çıkışları (gider defteri), en yeni önce.</summary>
    public async Task<List<CashMovementDto>> TodayMovementsAsync(CancellationToken ct)
    {
        var day = await GetOpenDayAsync(ct);
        return day is null ? [] : await reports.MovementsAsync(day.Id, ct);
    }

    public async Task<SessionSummaryDto> GetMySessionSummaryAsync(CancellationToken ct) =>
        await reports.SessionSummaryAsync((await MySessionAsync(ct)).Id, ct);

    public async Task<SessionSummaryDto> CloseSessionAsync(CloseSessionRequest request, CancellationToken ct)
    {
        if (request.CountedCash < 0) throw new BusinessException("Sayılan tutar negatif olamaz.");
        var session = await MySessionAsync(ct);
        var summary = await reports.SessionSummaryAsync(session.Id, ct);

        session.ExpectedCash = summary.ExpectedCash;
        session.CountedCash = request.CountedCash;
        session.ClosedAt = DateTimeOffset.UtcNow;
        audit.Log("Cash.SessionClosed", nameof(CashSession), session.Id,
            new { summary.ExpectedCash, request.CountedCash, Difference = request.CountedCash - summary.ExpectedCash });
        await db.SaveChangesAsync(ct);
        await notifier.DayChangedAsync();
        return await reports.SessionSummaryAsync(session.Id, ct);
    }

    public async Task<DayReportDto> CloseDayAsync(CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.CloseBusinessDay, null, ct);
        using var _ = await locks.AcquireAsync(DayLockKey, ct);
        var day = await GetOpenDayAsync(ct) ?? throw new BusinessException("Açık iş günü yok.");

        var openChecks = await db.Checks.CountAsync(c => c.BusinessDayId == day.Id && c.Status == CheckStatus.Open, ct);
        if (openChecks > 0) throw new BusinessException($"{openChecks} açık adisyon var. Gün sonu için tüm hesaplar kapanmalı.");
        var openSessions = await db.CashSessions.CountAsync(s => s.BusinessDayId == day.Id && s.ClosedAt == null, ct);
        if (openSessions > 0) throw new BusinessException($"{openSessions} kasa hâlâ açık. Önce kasaları sayıp kapatın.");

        day.Status = BusinessDayStatus.Closed;
        day.ClosedAt = DateTimeOffset.UtcNow;
        day.ClosedById = user.Id;
        audit.Log("Day.Closed", nameof(BusinessDay), day.Id, new { day.Date, day.LastCheckNo });
        await db.SaveChangesAsync(ct);
        await notifier.DayChangedAsync();
        return await reports.DayReportAsync(day.Id, ct);
    }
}
