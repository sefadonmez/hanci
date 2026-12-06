using System.Collections.Concurrent;
using Microsoft.IdentityModel.JsonWebTokens;
using System.Security.Claims;
using System.Security.Cryptography;
using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Hanci.Server.Services;

/// <summary>JWT imza anahtarı: ilk çalıştırmada üretilir, veri klasöründe saklanır.</summary>
public sealed class JwtKeyProvider
{
    public SymmetricSecurityKey Key { get; }

    public JwtKeyProvider(ServerPaths paths)
    {
        var file = Path.Combine(paths.DataFolder, "jwt.key");
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(paths.DataFolder);
            File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(64));
        }
        Key = new SymmetricSecurityKey(File.ReadAllBytes(file));
    }
}

/// <summary>
/// Sunucu veri klasörü (JWT anahtarı, güncelleme dosyaları). Kurulumda %ProgramData%\Hanci: sadece yöneticiler okuyabilir.
/// Geliştirmede kullanıcı klasörü kullanılır (yönetici yetkisi gerekmesin, kurulu sürümle karışmasın).
/// </summary>
public sealed class ServerPaths(IConfiguration config, IHostEnvironment env)
{
    public string DataFolder { get; } = config["Hanci:DataFolder"] is { Length: > 0 } f ? f
        : env.IsDevelopment() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HanciDev", "sunucu")
        : ServerSetup.DataRoot;
}

/// <summary>PIN ile giriş, PIN deneme sınırı ve yönetici onayı.</summary>
public sealed class AuthService(HanciDbContext db, JwtKeyProvider keys, LoginThrottle throttle, CurrentUser current, AuditService audit, IHttpContextAccessor http, DeviceGate devices)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(14);

    /// <summary>
    /// Sadece PIN ile giriş: PIN personeli tanımlar (PIN'ler benzersiz tutulur).
    /// Deneme sınırı cihaz (IP) bazındadır: 5 hatalı denemede 1 dakika kilit.
    /// </summary>
    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        // Sadece onaylı cihazdan: ağdaki yabancı bir cihaz PIN deneyemez
        await devices.EnsureApprovedDeviceAsync(http.HttpContext, ct);
        var device = "ip:" + (http.HttpContext?.Connection.RemoteIpAddress?.ToString() ?? "?");
        throttle.EnsureNotLocked(device);
        if (!SecretHasher.IsValidPin(request.Pin))
            throw new BusinessException("PIN 4-6 haneli olmalı.", StatusCodes.Status401Unauthorized);

        var matches = await PinDirectory.FindAsync(db, request.Pin, excludeUserId: null, ct);
        if (matches.Count == 0)
        {
            throttle.RegisterFailure(device);
            audit.Log("User.LoginFailed", nameof(Domain.Entities.User), null, new { Device = device });
            await db.SaveChangesAsync(ct);
            throw new BusinessException("PIN hatalı.", StatusCodes.Status401Unauthorized);
        }
        if (matches.Count > 1)
            throw new BusinessException("Bu PIN birden fazla personelde tanımlı. Yönetici, personelin PIN'lerini farklı yapmalı.", StatusCodes.Status401Unauthorized);

        throttle.Reset(device);
        var user = await db.Users.Include(u => u.Role!).ThenInclude(r => r.Permissions)
            .FirstAsync(u => u.Id == matches[0], ct);
        var permissions = user.Role!.Permissions.Select(p => p.Permission.ToString()).ToList();

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Role, user.Role.Name),
            new(DeviceGate.TerminalClaim, current.RequireTerminal().ToString()),
        };
        claims.AddRange(permissions.Select(p => new Claim(CurrentUser.PermissionClaim, p)));

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "hanci",
            Audience = "hanci",
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.Add(TokenLifetime),
            SigningCredentials = new SigningCredentials(keys.Key, SecurityAlgorithms.HmacSha256),
        });

        audit.Log("User.Login", nameof(Domain.Entities.User), user.Id, userId: user.Id);
        await db.SaveChangesAsync(ct);
        var defaultPin = request.Pin == Seeder.DefaultAdminPin;
        return new LoginResponse(token, new UserInfo(user.Id, user.FullName, user.Role.Name, permissions), defaultPin);
    }

    /// <summary>
    /// Kullanıcının yetkisi varsa kendisi; yoksa verilen PIN'e sahip, yetkili bir personel onaylar.
    /// Onaylayanın Id'si döner (işlem kaydına yazılır).
    /// </summary>
    public async Task<Guid> AuthorizeAsync(Permission permission, string? approverPin, CancellationToken ct)
    {
        if (current.Has(permission.ToString())) return current.Id;

        var name = Permissions.TurkishNames.GetValueOrDefault(permission.ToString(), permission.ToString());
        if (string.IsNullOrWhiteSpace(approverPin)) throw new ApprovalRequiredException(name);

        // Yetkili kişi sayısı az olduğu için tek tek denemek hızlıdır.
        var candidates = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.Role!.Permissions.Any(p => p.Permission == permission))
            .Select(u => new { u.Id, u.PinHash }).ToListAsync(ct);

        var key = "approve:" + current.Id;
        throttle.EnsureNotLocked(key);
        var match = candidates.AsParallel().FirstOrDefault(c => SecretHasher.Verify(approverPin, c.PinHash));
        if (match is not null) { throttle.Reset(key); return match.Id; }

        throttle.RegisterFailure(key);
        throw new BusinessException("Onay PIN'i hatalı veya bu kişinin yetkisi yok.", StatusCodes.Status403Forbidden);
    }
}

/// <summary>
/// 5 hatalı denemeden sonra kilit; her yeni kilit öncekinin iki katı sürer (1, 2, 4 ... en fazla 60 dakika),
/// doğru girişte sıfırlanır. 4 haneli PIN'in denenerek bulunmasını önler.
/// </summary>
public sealed class LoginThrottle(TimeProvider time)
{
    private const int MaxFailures = 5;
    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset LockedUntil, int Locks)> _state = new();

    public static TimeSpan LockDuration(int previousLocks) => TimeSpan.FromMinutes(Math.Min(60, 1 << Math.Min(previousLocks, 6)));

    public bool IsLocked(string key) =>
        _state.TryGetValue(key, out var s) && s.LockedUntil > time.GetUtcNow();

    public void EnsureNotLocked(string key)
    {
        if (_state.TryGetValue(key, out var s) && s.LockedUntil > time.GetUtcNow())
        {
            var minutes = Math.Max(1, (int)Math.Ceiling((s.LockedUntil - time.GetUtcNow()).TotalMinutes));
            throw new BusinessException($"Çok fazla hatalı deneme. {minutes} dakika sonra tekrar deneyin.", StatusCodes.Status429TooManyRequests);
        }
    }

    public void RegisterFailure(string key) => _state.AddOrUpdate(key,
        _ => (1, DateTimeOffset.MinValue, 0),
        (_, s) => s.Failures + 1 >= MaxFailures ? (0, time.GetUtcNow().Add(LockDuration(s.Locks)), s.Locks + 1) : (s.Failures + 1, s.LockedUntil, s.Locks));

    public void Reset(string key) => _state.TryRemove(key, out _);
}

/// <summary>
/// PIN'den personel bulma. PIN'ler tuzlu PBKDF2 ile saklandığı için aranamaz; her personelin hash'i
/// paralel doğrulanır (restoran kadrosu küçüktür, 30 kişide bile bir saniyenin altında).
/// </summary>
public static class PinDirectory
{
    public static async Task<List<Guid>> FindAsync(HanciDbContext db, string pin, Guid? excludeUserId, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.DeletedAt == null && (excludeUserId == null || u.Id != excludeUserId))
            .Select(u => new { u.Id, u.PinHash }).ToListAsync(ct);
        return users.AsParallel().Where(u => SecretHasher.Verify(pin, u.PinHash)).Select(u => u.Id).ToList();
    }

    /// <summary>PIN başka bir aktif personelde varsa hata verir (sadece PIN ile giriş için PIN'ler benzersiz olmalı).</summary>
    public static async Task EnsureUniqueAsync(HanciDbContext db, string pin, Guid? userId, CancellationToken ct)
    {
        if ((await FindAsync(db, pin, userId, ct)).Count > 0)
            throw new BusinessException("Bu PIN başka bir personelde kullanılıyor. Farklı bir PIN seçin.");
    }
}
