using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>Masa rezervasyonları. Aynı masaya çakışan iki rezervasyon verilmez.</summary>
public sealed class ReservationService(HanciDbContext db, CurrentUser user, AuthService auth, AuditService audit, Notifier notifier)
{
    public async Task<List<ReservationDto>> ListAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) (from, to) = (to, from);
        static DateTimeOffset Start(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
        }
        var (start, end) = (Start(from), Start(to.AddDays(1)));
        var rows = await (from r in db.Reservations.AsNoTracking()
                          where r.At >= start && r.At < end
                          join u in db.Users on r.CreatedById equals u.Id
                          orderby r.At
                          select new { r, TableName = r.Table != null ? r.Table.Name : null, AreaName = r.Table != null ? r.Table.Area!.Name : null, u.FullName })
            .ToListAsync(ct);
        return rows.Select(x => new ReservationDto(x.r.Id, x.r.CustomerName, x.r.Phone, x.r.GuestCount, x.r.At, x.r.DurationMinutes,
            x.r.TableId, x.TableName is null ? null : $"{x.AreaName} / {x.TableName}", x.r.Note, (ReservationStatusDto)x.r.Status, x.FullName)).ToList();
    }

    public async Task<Guid> SaveAsync(SaveReservationRequest r, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.ManageReservations, null, ct);
        var name = string.IsNullOrWhiteSpace(r.CustomerName) ? throw new BusinessException("Rezervasyon adı yazılmalı.") : r.CustomerName.Trim();
        if (r.GuestCount is < 1 or > 500) throw new BusinessException("Kişi sayısı 1 ile 500 arasında olmalı.");
        if (r.DurationMinutes is < 15 or > 24 * 60) throw new BusinessException("Süre 15 dakika ile 24 saat arasında olmalı.");
        r = r with { At = r.At.ToUniversalTime() }; // veritabanı UTC ister
        var phone = Mapping.NormalizePhone(r.Phone);
        if (phone.Length is > 0 and (< 7 or > 15)) throw new BusinessException("Telefon numarası geçersiz.");

        var res = r.Id == Guid.Empty ? null : await db.Reservations.FirstOrDefaultAsync(x => x.Id == r.Id, ct) ?? throw new NotFoundException("Rezervasyon");
        if (res is null && r.At < DateTimeOffset.UtcNow.AddHours(-1)) throw new BusinessException("Geçmiş bir saate rezervasyon yazılamaz.");

        if (r.TableId is { } tableId)
        {
            var table = await db.Tables.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tableId && t.IsActive, ct) ?? throw new NotFoundException("Masa");
            var end = r.At.AddMinutes(r.DurationMinutes);
            // Çakışma: aynı masada süreleri kesişen başka aktif rezervasyon
            var others = await db.Reservations.AsNoTracking()
                .Where(x => x.TableId == tableId && x.Id != r.Id && x.Status == ReservationStatus.Booked && x.At < end && x.At > r.At.AddHours(-24))
                .ToListAsync(ct);
            if (others.FirstOrDefault(x => x.At.AddMinutes(x.DurationMinutes) > r.At) is { } clash)
                throw new BusinessException($"Masa {table.Name} {clash.At.ToLocalTime():HH:mm}'de {clash.CustomerName} adına ayrılmış.");
            if (table.Capacity > 0 && r.GuestCount > table.Capacity * 2)
                throw new BusinessException($"Masa {table.Name} {table.Capacity} kişilik; {r.GuestCount} kişi için başka masa seçin.");
        }

        if (res is null)
        {
            res = new Reservation { CustomerName = name, CreatedById = user.Id };
            db.Reservations.Add(res);
        }
        else res.UpdatedAt = DateTimeOffset.UtcNow;
        res.CustomerName = name;
        res.Phone = phone.Length == 0 ? null : phone;
        res.CustomerId = phone.Length == 0 ? null
            : await db.Customers.Where(c => c.Phone == phone && c.DeletedAt == null).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        res.GuestCount = r.GuestCount;
        res.At = r.At.ToUniversalTime();
        res.DurationMinutes = r.DurationMinutes;
        res.TableId = r.TableId;
        res.Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim()[..Math.Min(500, r.Note.Trim().Length)];

        audit.Log("Reservation.Saved", nameof(Reservation), res.Id, new { name, r.GuestCount, At = res.At, r.TableId });
        await db.SaveChangesAsync(ct);
        await notifier.ReservationsChangedAsync();
        await notifier.TablesChangedAsync();
        return res.Id;
    }

    public async Task SetStatusAsync(Guid id, ReservationStatusRequest r, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.ManageReservations, null, ct);
        var res = await db.Reservations.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Rezervasyon");
        res.Status = (ReservationStatus)r.Status;
        res.UpdatedAt = DateTimeOffset.UtcNow;
        audit.Log("Reservation.Status", nameof(Reservation), res.Id, new { res.CustomerName, Status = res.Status.ToString() });
        await db.SaveChangesAsync(ct);
        await notifier.ReservationsChangedAsync();
        await notifier.TablesChangedAsync();
    }
}
