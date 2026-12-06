using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Mesai: personel giriş ekranında PIN'iyle "Mesai başla / bitir" der.
/// Programa giriş yapmak gerekmez; mutfak personeli gibi programı kullanmayanlar da mesai tutabilir.
/// </summary>
public sealed class ShiftService(HanciDbContext db, CurrentUser current, AuditService audit, LoginThrottle throttle, IHttpContextAccessor http, DeviceGate devices)
{
    public async Task<ShiftClockResponse> ClockAsync(ShiftClockRequest r, CancellationToken ct)
    {
        await devices.EnsureApprovedDeviceAsync(http.HttpContext, ct); // onaysız cihazdan PIN denenemez
        var throttleKey = "mesai:" + (http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "?");
        throttle.EnsureNotLocked(throttleKey);
        if (string.IsNullOrWhiteSpace(r.Pin) || !SecretHasher.IsValidPin(r.Pin)) throw new BusinessException("PIN 4-6 haneli olmalı.");

        var matches = await PinDirectory.FindAsync(db, r.Pin, null, ct);
        var person = matches.Count == 1 ? await db.Users.FirstAsync(u => u.Id == matches[0], ct) : null;
        if (person is null)
        {
            throttle.RegisterFailure(throttleKey);
            throw new BusinessException("PIN hatalı.", StatusCodes.Status401Unauthorized);
        }
        throttle.Reset(throttleKey);

        var now = DateTimeOffset.UtcNow;
        var open = await db.StaffShifts.FirstOrDefaultAsync(s => s.UserId == person.Id && s.EndedAt == null, ct);
        if (open is not null)
        {
            open.EndedAt = now;
            audit.Log("Shift.Ended", nameof(StaffShift), open.Id, new { person.FullName, Hours = Math.Round((now - open.StartedAt).TotalHours, 2) }, person.Id);
            await db.SaveChangesAsync(ct);
            return new ShiftClockResponse(person.FullName, false, now, now - open.StartedAt);
        }

        var shift = new StaffShift { UserId = person.Id, StartedAt = now, TerminalId = await KnownTerminalAsync(ct) };
        db.StaffShifts.Add(shift);
        audit.Log("Shift.Started", nameof(StaffShift), shift.Id, new { person.FullName }, person.Id);
        await db.SaveChangesAsync(ct);
        return new ShiftClockResponse(person.FullName, true, now, null);
    }

    private async Task<Guid?> KnownTerminalAsync(CancellationToken ct) =>
        current.TerminalId is { } id && await db.Terminals.AnyAsync(t => t.Id == id, ct) ? id : null;

    /// <summary>Şu an mesaide olanlar.</summary>
    public async Task<List<OpenShiftDto>> OpenAsync(CancellationToken ct) =>
        await db.StaffShifts.AsNoTracking().Where(s => s.EndedAt == null).OrderBy(s => s.StartedAt)
            .Select(s => new OpenShiftDto(s.UserId, s.User!.FullName, s.StartedAt)).ToListAsync(ct);

    /// <summary>Yönetici, unutulmuş açık mesaiyi kapatır (çıkışı basılmamış).</summary>
    public async Task CloseForAsync(Guid userId, CancellationToken ct)
    {
        var open = await db.StaffShifts.Include(s => s.User).FirstOrDefaultAsync(s => s.UserId == userId && s.EndedAt == null, ct)
            ?? throw new NotFoundException("Açık mesai");
        open.EndedAt = DateTimeOffset.UtcNow;
        audit.Log("Shift.ClosedByManager", nameof(StaffShift), open.Id, new { open.User?.FullName });
        await db.SaveChangesAsync(ct);
    }
}
