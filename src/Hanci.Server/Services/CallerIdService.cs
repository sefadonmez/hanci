using System.Security.Cryptography;
using System.Text;
using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Caller ID: telefon çalınca numara buraya bildirilir (santral/VoIP, Caller ID cihazı veya ekrandan elle).
/// Numara müşteri kartıyla eşleştirilir ve tüm ekranlara müşteri bilgisi + son siparişleriyle gönderilir.
/// </summary>
public sealed class CallerIdService(HanciDbContext db, CurrentUser user, AuditService audit, Notifier notifier, SettingsService settings,
    LoginThrottle throttle, IHttpContextAccessor http)
{
    /// <summary>Aynı numara 20 sn içinde tekrar bildirilirse (cihaz her çalışta gönderiyorsa) yeni kayıt açılmaz.</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(20);

    /// <summary>Dışarıdan (santral, cihaz) gelen bildirimin anahtarını doğrular. Anahtar ayarlanmadıysa kabul edilmez.</summary>
    public async Task EnsureKeyAsync(string? key, CancellationToken ct)
    {
        // Anahtar denenerek bulunamasın: aynı adresten 5 hatalı denemede kilit (her seferinde iki katı)
        var throttleKey = "callerid:" + (http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "?");
        throttle.EnsureNotLocked(throttleKey);
        var expected = await settings.GetAsync(SettingKeys.CallerIdKey, ct);
        if (expected.Length == 0)
            throw new BusinessException("Caller ID anahtarı ayarlanmamış (Ayarlar > Caller ID anahtarı).", StatusCodes.Status403Forbidden);
        if (key is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(expected)))
        {
            throttle.RegisterFailure(throttleKey);
            throw new BusinessException("Caller ID anahtarı hatalı.", StatusCodes.Status403Forbidden);
        }
        throttle.Reset(throttleKey);
    }

    public async Task<IncomingCallDto> RegisterAsync(IncomingCallRequest r, CancellationToken ct)
    {
        var phone = Mapping.NormalizePhone(r.Phone);
        if (phone.Length is > 0 and (< 7 or > 15)) phone = ""; // anlamsız numara: gizli numara say
        var now = DateTimeOffset.UtcNow;
        var line = Clean(r.Line, 20);
        var source = Clean(r.Source, 100);

        var call = phone.Length == 0 ? null : await db.CallLogs
            .Where(c => c.Phone == phone && c.ReceivedAt > now - Debounce).OrderByDescending(c => c.ReceivedAt).FirstOrDefaultAsync(ct);
        var isNew = call is null;
        var customer = phone.Length == 0 ? null
            : await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Phone == phone && c.DeletedAt == null, ct);
        if (call is null)
        {
            call = new CallLog { Phone = phone.Length == 0 ? null : phone, CustomerId = customer?.Id, Source = source, Line = line, ReceivedAt = now };
            db.CallLogs.Add(call);
            audit.Log("Call.Incoming", nameof(CallLog), call.Id, new { Phone = phone, Customer = customer?.Name, Source = source, Line = line });
            await db.SaveChangesAsync(ct);
        }

        var dto = new IncomingCallDto(call.Id, call.Phone, call.Phone is { } p ? Mapping.FormatPhone(p) : "Gizli numara", call.Line, call.ReceivedAt,
            customer?.ToDto(), customer is null ? [] : await RecentOrdersAsync(customer.Id, 5, ct),
            customer?.LoyaltyPoints ?? 0, customer?.AccountBalance ?? 0);
        if (isNew) await notifier.IncomingCallAsync(dto);
        return dto;
    }

    /// <summary>Müşterinin son siparişleri (iptal edilenler hariç) ve ürünleri.</summary>
    public async Task<List<RecentOrderDto>> RecentOrdersAsync(Guid customerId, int take, CancellationToken ct)
    {
        var checks = await db.Checks.AsNoTracking()
            .Where(c => c.CustomerId == customerId && c.Status != CheckStatus.Cancelled)
            .OrderByDescending(c => c.OpenedAt).Take(take)
            .Include(c => c.Items.Where(i => i.Status != CheckItemStatus.Cancelled)).ThenInclude(i => i.Modifiers)
            .AsSplitQuery().ToListAsync(ct);
        return checks.Select(c => new RecentOrderDto(c.Id, c.CheckNo, c.OpenedAt, (OrderTypeDto)c.OrderType, c.Total,
            c.Items.OrderBy(i => i.CreatedAt)
                .GroupBy(i => (i.DisplayName(), string.Join(", ", i.Modifiers.Select(m => m.Name).Order())))
                .Select(g => $"{g.Sum(i => i.Quantity):0.##} x {g.Key.Item1}{(g.Key.Item2.Length > 0 ? $" ({g.Key.Item2})" : "")}")
                .ToList())).ToList();
    }

    public async Task<List<CallLogDto>> ListAsync(bool onlyMissed, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow.AddDays(-7);
        var q = db.CallLogs.AsNoTracking().Where(c => c.ReceivedAt > since);
        if (onlyMissed) q = q.Where(c => c.CheckId == null && c.HandledAt == null);
        var rows = await (from c in q
                          join k in db.Checks on c.CheckId equals k.Id into checks
                          from k in checks.DefaultIfEmpty()
                          orderby c.ReceivedAt descending
                          select new { c, CustomerName = c.Customer != null ? c.Customer.Name : null, CheckNo = k == null ? (int?)null : k.CheckNo })
            .Take(300).ToListAsync(ct);
        return rows.Select(x => new CallLogDto(x.c.Id, x.c.Phone, x.c.Phone is { } p ? Mapping.FormatPhone(p) : "Gizli numara", x.CustomerName,
            x.c.ReceivedAt, x.c.Source, x.c.Line, x.c.CheckId, x.CheckNo, x.c.HandledAt is not null || x.c.CheckId is not null)).ToList();
    }

    /// <summary>Aramadan sipariş açıldı: arama "siparişe dönüştü" olur.</summary>
    public async Task LinkAsync(Guid callId, LinkCallRequest r, CancellationToken ct)
    {
        var call = await db.CallLogs.FirstOrDefaultAsync(c => c.Id == callId, ct) ?? throw new NotFoundException("Arama");
        if (!await db.Checks.AnyAsync(c => c.Id == r.CheckId, ct)) throw new NotFoundException("Adisyon");
        call.CheckId = r.CheckId;
        call.HandledAt ??= DateTimeOffset.UtcNow;
        call.HandledById ??= user.Id;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Siparişsiz arama "ilgilenildi" (geri arandı, yanlış numara...).</summary>
    public async Task HandleAsync(Guid callId, CancellationToken ct)
    {
        var call = await db.CallLogs.FirstOrDefaultAsync(c => c.Id == callId, ct) ?? throw new NotFoundException("Arama");
        call.HandledAt ??= DateTimeOffset.UtcNow;
        call.HandledById ??= user.Id;
        await db.SaveChangesAsync(ct);
    }

    private static string? Clean(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > max ? t[..max] : s.Trim();
}
