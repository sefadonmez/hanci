using System.Net;
using System.Security.Cryptography;
using System.Text;
using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Cihaz onayı (1.4). Ağa giren her cihaz kendini kaydettirebilir ama yönetici onaylamadan PIN deneyemez:
/// giriş ve mesai uç noktaları sadece onaylı cihazın anahtarıyla gelen isteği kabul eder.
/// Böylece müşteri Wi-Fi'sindeki bir telefon otomatik PIN denemesi yapamaz.
/// Anahtarın kendisi sadece cihazda durur; sunucuda SHA-256 özeti saklanır.
/// </summary>
public sealed class DeviceGate(IServiceScopeFactory scopes)
{
    private sealed record Snapshot(DateTime At, Dictionary<Guid, (string? KeyHash, bool Usable)> Terminals, HashSet<Guid> ActiveUsers);
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(10);
    private volatile Snapshot? _snap;
    private readonly SemaphoreSlim _load = new(1, 1);

    public const string TerminalClaim = "term";
    public const int MaxPending = 20;

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    public void Invalidate() => _snap = null;

    private async Task<Snapshot> GetAsync(CancellationToken ct)
    {
        if (_snap is { } s && DateTime.UtcNow - s.At < Ttl) return s;
        await _load.WaitAsync(ct);
        try
        {
            if (_snap is { } s2 && DateTime.UtcNow - s2.At < Ttl) return s2;
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
            var terminals = await db.Terminals.AsNoTracking().Where(t => t.DeletedAt == null)
                .Select(t => new { t.Id, t.KeyHash, Usable = t.IsActive && t.ApprovedAt != null }).ToListAsync(ct);
            var users = await db.Users.AsNoTracking().Where(u => u.IsActive && u.DeletedAt == null).Select(u => u.Id).ToListAsync(ct);
            return _snap = new Snapshot(DateTime.UtcNow, terminals.ToDictionary(t => t.Id, t => (t.KeyHash, t.Usable)), users.ToHashSet());
        }
        finally { _load.Release(); }
    }

    /// <summary>İstek onaylı, etkin bir cihazdan ve o cihazın anahtarıyla mı geldi?</summary>
    public async Task<bool> IsApprovedDeviceAsync(HttpContext ctx, CancellationToken ct)
    {
        if (!Guid.TryParse(ctx.Request.Headers[ApiConstants.TerminalHeader].ToString(), out var id)) return false;
        var key = ctx.Request.Headers[ApiConstants.DeviceKeyHeader].ToString();
        if (key.Length is 0 or > 200) return false;
        var snap = await GetAsync(ct);
        return snap.Terminals.TryGetValue(id, out var t) && t.Usable && t.KeyHash is not null
               && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(t.KeyHash), Encoding.ASCII.GetBytes(Hash(key)));
    }

    public async Task EnsureApprovedDeviceAsync(HttpContext? ctx, CancellationToken ct)
    {
        if (ctx is null || !await IsApprovedDeviceAsync(ctx, ct))
            throw new BusinessException("Bu cihaz Ana PC'de onaylı değil. Yönetici, Ana PC'de Yönetim > Yazıcı ve Cihazlar'dan bu cihazı onaylamalı.",
                StatusCodes.Status403Forbidden);
    }

    /// <summary>Oturum hâlâ geçerli mi: personel etkin ve giriş yaptığı cihaz hâlâ onaylı (silinen/kapatılan cihaz veya personel en geç 10 sn içinde düşer).</summary>
    public async Task<bool> IsSessionValidAsync(Guid userId, Guid terminalId, CancellationToken ct)
    {
        var snap = await GetAsync(ct);
        return snap.ActiveUsers.Contains(userId) && snap.Terminals.TryGetValue(terminalId, out var t) && t.Usable;
    }
}

/// <summary>Cihaz kaydı ve onayı.</summary>
public sealed class DeviceService(HanciDbContext db, DeviceGate gate, AuditService audit, IHttpContextAccessor http)
{
    public async Task<TerminalInfo> RegisterAsync(RegisterTerminalRequest r, CancellationToken ct)
    {
        var name = r.Name.Trim();
        if (name.Length is 0 or > 100) throw new BusinessException("Cihaz adı geçersiz.");
        var now = DateTimeOffset.UtcNow;
        string? newKey = null;

        Terminal? t = null;
        if (r.DeviceKey is { Length: > 0 and <= 200 } key)
        {
            var hash = DeviceGate.Hash(key);
            t = await db.Terminals.FirstOrDefaultAsync(x => x.KeyHash == hash && x.DeletedAt == null, ct);
        }

        if (t is not null)
        {
            // Cihaz adını bilgisayarda değiştirdiyse: ad boşsa kaydı güncelle
            if (t.Name != name)
            {
                if (await db.Terminals.AnyAsync(x => x.Name == name && x.Id != t.Id && x.DeletedAt == null, ct))
                    throw new BusinessException("Bu cihaz adı başka bir cihazda kullanılıyor. Farklı bir ad yazın.", StatusCodes.Status409Conflict);
                t.Name = name;
            }
        }
        else
        {
            var byName = await db.Terminals.FirstOrDefaultAsync(x => x.Name == name && x.DeletedAt == null, ct);
            var fromMainPc = http.HttpContext?.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
            if (byName is not null && fromMainPc)
            {
                // Ana PC'nin kendisi (Windows yeniden kuruldu, yedekten geri yüklendi): kendi kaydını yeni anahtarla geri alır
                byName.KeyHash = DeviceGate.Hash(newKey = DeviceGate.NewKey());
                byName.ApprovedAt ??= now;
                audit.Log("Terminal.Reclaimed", nameof(Terminal), byName.Id, new { byName.Name });
                t = byName;
            }
            else if (byName is not null)
            {
                // 1.4 öncesinden kalan cihaz: eski kimliğini (bilgisayarında kayıtlı) bilerek anahtarını alır. Adı bilmek yetmez.
                if (byName.KeyHash is not null || r.TerminalId != byName.Id)
                    throw new BusinessException("Bu cihaz adı Ana PC'de başka bir cihaza ait. Farklı bir ad yazın; ya da bu bilgisayar yeniden kurulduysa " +
                                                "yönetici eski kaydı Yönetim > Yazıcı ve Cihazlar'dan silsin.", StatusCodes.Status409Conflict);
                byName.KeyHash = DeviceGate.Hash(newKey = DeviceGate.NewKey());
                t = byName;
            }
            else
            {
                if (await db.Terminals.CountAsync(x => x.ApprovedAt == null && x.DeletedAt == null, ct) >= DeviceGate.MaxPending)
                    throw new BusinessException("Onay bekleyen çok fazla cihaz var. Yönetici, Yönetim > Yazıcı ve Cihazlar'dan gereksizleri silmeli.",
                        StatusCodes.Status429TooManyRequests);
                // Ana PC'nin kendisi ve kurulumdaki ilk cihaz onaysız kalmaz (yoksa kimse onaylayamazdı)
                var remote = http.HttpContext?.Connection.RemoteIpAddress;
                var auto = (remote is not null && IPAddress.IsLoopback(remote)) || !await db.Terminals.AnyAsync(ct);
                t = new Terminal { Name = name, Type = (Domain.TerminalType)r.Type, KeyHash = DeviceGate.Hash(newKey = DeviceGate.NewKey()), ApprovedAt = auto ? now : null };
                db.Terminals.Add(t);
                audit.Log("Terminal.Registered", nameof(Terminal), t.Id, new { t.Name, Approved = auto, Device = remote?.ToString() });
            }
        }

        if (!t.IsActive) throw new BusinessException("Bu cihaz yönetici tarafından devre dışı bırakılmış.", StatusCodes.Status403Forbidden);
        t.LastSeenAt = now;
        await db.SaveChangesAsync(ct);
        gate.Invalidate();
        return new TerminalInfo(t.Id, t.Name, (TerminalTypeDto)t.Type, newKey, t.ApprovedAt is not null);
    }

    public async Task ApproveAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Terminals.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Cihaz");
        if (t.ApprovedAt is not null) return;
        t.ApprovedAt = DateTimeOffset.UtcNow;
        audit.Log("Terminal.Approved", nameof(Terminal), t.Id, new { t.Name });
        await db.SaveChangesAsync(ct);
        gate.Invalidate();
    }

    public Task<int> PendingCountAsync(CancellationToken ct) =>
        db.Terminals.CountAsync(x => x.ApprovedAt == null && x.DeletedAt == null, ct);
}
