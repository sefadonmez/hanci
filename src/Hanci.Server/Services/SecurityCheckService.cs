using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;

namespace Hanci.Server.Services;

/// <summary>
/// Güvenlik kontrolü: Ana PC'de çalışır, sadece okur (Windows kayıt defteri, veritabanı ayarları, Hancı ayarları).
/// Hiçbir ayarı kendiliğinden değiştirmez; her bulgu için ne yapılacağını yazar.
/// </summary>
public sealed class SecurityCheckService(HanciDbContext db, BackupService backup, UpdateService updates, PatronService patron,
    TelegramService telegram, ILogger<SecurityCheckService> logger)
{
    /// <summary>Tahmin edilmesi kolay PIN'ler (1234 ayrıca denetlenir).</summary>
    public static readonly string[] WeakPins =
    [
        "0000", "1111", "2222", "3333", "4444", "5555", "6666", "7777", "8888", "9999",
        "4321", "1212", "1122", "2580", "0123", "12345", "123456", "111111", "000000", "654321",
    ];

    public async Task<SecurityReportDto> RunAsync(CancellationToken ct)
    {
        var checks = new List<SecurityCheckDto>();
        async Task Add(Func<Task<SecurityCheckDto>> check, string title)
        {
            try { checks.Add(await check()); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Güvenlik kontrolü: {Title}", title);
                checks.Add(new(title, SecurityLevelDto.Info, "Kontrol edilemedi: " + ex.Message));
            }
        }

        await Add(PinsAsync, "Personel PIN'leri");
        await Add(AdminsAsync, "Yönetici yetkisi");
        await Add(FailedLoginsAsync, "Hatalı giriş denemeleri");
        await Add(BackupAsync, "Yedekleme");
        await Add(BackupCopyAsync, "Yedeğin ikinci kopyası");
        await Add(() => Task.FromResult(Firewall()), "Windows güvenlik duvarı");
        await Add(() => Task.FromResult(RemoteDesktop()), "Uzak Masaüstü");
        await Add(DatabaseAsync, "Veritabanı erişimi");
        await Add(UpdateAsync, "Hancı sürümü");
        await Add(() => Task.FromResult(Patron()), "Patron sayfası");
        await Add(TelegramAsync, "Telegram");
        checks.Add(new("Müşteri Wi-Fi'si", SecurityLevelDto.Info,
            "Bu bilgisayardan otomatik anlaşılamaz.",
            "Müşterilere verdiğiniz Wi-Fi, kasa ve garson bilgisayarlarının bağlı olduğu ağdan ayrı olmalı (modemde \"Misafir ağı\" açın). " +
            "Aynı ağdaysa müşterinin telefonu Hancı'nın kapısına ulaşabilir; PIN ve deneme kilidi yine korur ama ayrı ağ en sağlamıdır."));

        return new SecurityReportDto(DateTimeOffset.UtcNow, Environment.MachineName,
            checks.OrderByDescending(c => c.Level).ToList());
    }

    // ---------- Personel ----------

    private async Task<SecurityCheckDto> PinsAsync()
    {
        const string title = "Personel PIN'leri";
        var users = await db.Users.AsNoTracking().Where(u => u.IsActive && u.DeletedAt == null)
            .Select(u => new { u.FullName, u.PinHash }).ToListAsync();
        var defaultPin = users.AsParallel().Where(u => SecretHasher.Verify(Seeder.DefaultAdminPin, u.PinHash)).Select(u => u.FullName).ToList();
        if (defaultPin.Count > 0)
            return new(title, SecurityLevelDto.Danger, $"İlk kurulum PIN'i ({Seeder.DefaultAdminPin}) hâlâ kullanılıyor: {string.Join(", ", defaultPin)}.",
                "Yönetim > Personel'den bu kişiye yeni bir PIN verin. Herkes bu PIN'i bilir.");
        var weak = users.AsParallel().Where(u => WeakPins.Any(p => SecretHasher.Verify(p, u.PinHash))).Select(u => u.FullName).OrderBy(n => n).ToList();
        if (weak.Count > 0)
            return new(title, SecurityLevelDto.Warning, $"Tahmin edilmesi kolay PIN kullananlar: {string.Join(", ", weak)}.",
                "0000, 1111, 4321 gibi PIN'ler kolay tahmin edilir. Yönetim > Personel'den değiştirin; yetkili kişilerde 6 haneli PIN önerilir.");
        return new(title, SecurityLevelDto.Ok, $"{users.Count} aktif personel; ilk kurulum PIN'i veya çok kolay PIN yok.");
    }

    private async Task<SecurityCheckDto> AdminsAsync()
    {
        const string title = "Yönetici yetkisi";
        var names = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.DeletedAt == null && u.Role!.Permissions.Any(p => p.Permission == Permission.ManageUsers || p.Permission == Permission.ManageSettings))
            .Select(u => u.FullName).OrderBy(n => n).ToListAsync();
        return names.Count > 3
            ? new(title, SecurityLevelDto.Warning, $"{names.Count} kişi personel veya ayarları yönetebiliyor: {string.Join(", ", names)}.",
                "Bu yetki az kişide olmalı. Gerekmeyenlerin rolünü Yönetim > Personel'den değiştirin.")
            : new(title, SecurityLevelDto.Ok, $"Personel ve ayarları yönetebilenler: {string.Join(", ", names)}.");
    }

    private async Task<SecurityCheckDto> FailedLoginsAsync()
    {
        const string title = "Hatalı giriş denemeleri";
        var since = DateTimeOffset.UtcNow.AddDays(-7);
        var failed = await db.AuditLogs.AsNoTracking()
            .Where(a => a.At >= since && (a.Action == "User.LoginFailed" || a.Action == "Patron.LoginFailed"))
            .GroupBy(a => a.Action).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
        var pos = failed.FirstOrDefault(f => f.Key == "User.LoginFailed")?.Count ?? 0;
        var pat = failed.FirstOrDefault(f => f.Key == "Patron.LoginFailed")?.Count ?? 0;
        var detail = $"Son 7 günde kasada {pos}, patron sayfasında {pat} hatalı deneme.";
        if (pat >= 5 || pos >= 50)
            return new(title, SecurityLevelDto.Warning, detail,
                "Birisi PIN veya şifre deniyor olabilir. Raporlar > İşlem Kaydı'nda \"giriş\" denemelerine bakın; gerekirse PIN'leri ve patron şifresini değiştirin.");
        return new(title, SecurityLevelDto.Ok, detail);
    }

    // ---------- Yedek ----------

    private async Task<SecurityCheckDto> BackupAsync()
    {
        const string title = "Yedekleme";
        var s = await backup.GetStatusAsync(CancellationToken.None);
        if (s.Last is null)
            return new(title, SecurityLevelDto.Danger, "Hiç yedek alınmamış" + (s.LastError is { } e ? $" (son hata: {e})." : "."),
                "Yönetim > Ayarlar > Yedekleme'den \"Şimdi Yedekle\"ye basın ve hatayı giderin.");
        var age = DateTimeOffset.UtcNow - s.Last.At;
        if (age > TimeSpan.FromDays(2))
            return new(title, SecurityLevelDto.Danger, $"Son yedek {(int)age.TotalDays} gün önce alınmış" + (s.LastError is { } e2 ? $" (son hata: {e2})." : "."),
                "Bilgisayar her gün yedekleme saatinde açık olmalı. Yönetim > Ayarlar > Yedekleme'den kontrol edin.");
        return new(title, SecurityLevelDto.Ok, $"Son yedek: {s.Last.At.ToLocalTime():dd.MM.yyyy HH:mm}.");
    }

    private async Task<SecurityCheckDto> BackupCopyAsync()
    {
        const string title = "Yedeğin ikinci kopyası";
        var s = await backup.GetStatusAsync(CancellationToken.None);
        if (string.IsNullOrWhiteSpace(s.CopyFolder))
            return new(title, SecurityLevelDto.Warning, "Yedekler sadece bu bilgisayarın diskinde.",
                "Disk bozulursa veya bilgisayara fidye yazılımı bulaşırsa yedek de gider. Yönetim > Ayarlar'dan bir USB bellek veya ikinci disk klasörü seçin.");
        if (s.CopyError is { } e)
            return new(title, SecurityLevelDto.Danger, $"İkinci kopya alınamıyor: {e}", "USB bellek takılı mı, klasör duruyor mu kontrol edin.");
        return new(title, SecurityLevelDto.Ok, $"İkinci kopya: {s.CopyFolder}" + (s.LastCopyAt is { } at ? $" (son: {at.ToLocalTime():dd.MM.yyyy HH:mm})." : "."));
    }

    // ---------- Windows ----------

    private static int? ReadDword(string path, string name) =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + path, name, null) is int v ? v : null;

    private static SecurityCheckDto Firewall()
    {
        const string title = "Windows güvenlik duvarı";
        const string policy = @"SOFTWARE\Policies\Microsoft\WindowsFirewall\";
        const string local = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
        var profiles = new[] { ("DomainProfile", "Etki alanı"), ("StandardProfile", "Özel"), ("PublicProfile", "Ortak") };
        var off = profiles.Where(p => (ReadDword(policy + p.Item1, "EnableFirewall") ?? ReadDword(local + p.Item1, "EnableFirewall")) == 0)
            .Select(p => p.Item2).ToList();
        return off.Count > 0
            ? new(title, SecurityLevelDto.Danger, $"Güvenlik duvarı kapalı: {string.Join(", ", off)} ağ.",
                "Windows Güvenliği > Güvenlik duvarı ve ağ koruması'ndan açın. Hancı kendi kurallarını ekler; açık olması çalışmasını engellemez.")
            : new(title, SecurityLevelDto.Ok, "Açık. Hancı'ya yalnızca yerel ağdan izin veriliyor.");
    }

    private static SecurityCheckDto RemoteDesktop()
    {
        const string title = "Uzak Masaüstü";
        var deny = ReadDword(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fDenyTSConnections")
                   ?? ReadDword(@"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections");
        return deny == 0
            ? new(title, SecurityLevelDto.Warning, "Bu bilgisayara Uzak Masaüstü ile bağlanılabiliyor.",
                "Kullanmıyorsanız kapatın: Ayarlar > Sistem > Uzak Masaüstü. Kullanıyorsanız modemde 3389 portunu asla internete açmayın; fidye yazılımlarının en sık girdiği kapıdır.")
            : new(title, SecurityLevelDto.Ok, "Kapalı.");
    }

    private async Task<SecurityCheckDto> DatabaseAsync()
    {
        const string title = "Veritabanı erişimi";
        var conn = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SHOW listen_addresses";
            var listen = (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
            var parts = listen.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return parts.All(p => p is "localhost" or "127.0.0.1" or "::1")
                ? new(title, SecurityLevelDto.Ok, "Veritabanı yalnızca bu bilgisayardan erişilebilir; garson PC'leri Hancı sunucusu üzerinden bağlanır.")
                : new(title, SecurityLevelDto.Danger, $"Veritabanı ağa açık (listen_addresses = {listen}).",
                    "Hancı bunu gerektirmez. PostgreSQL ayarında listen_addresses değerini localhost yapın.");
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    // ---------- Hancı ----------

    private async Task<SecurityCheckDto> UpdateAsync()
    {
        const string title = "Hancı sürümü";
        var s = await updates.GetStatusAsync(CancellationToken.None);
        if (s.Available is { } a)
            return new(title, SecurityLevelDto.Warning, $"Yeni sürüm var: {a.Version} (kurulu: {s.CurrentVersion}).",
                "Güncellemeler hata ve güvenlik düzeltmeleri içerir. Ana Menü > Güncelleme'den kurun.");
        return new(title, SecurityLevelDto.Ok, $"Kurulu sürüm {s.CurrentVersion}" + (s.LastCheckAt is { } at ? $"; son kontrol {at.ToLocalTime():dd.MM.yyyy HH:mm}." : "."));
    }

    private SecurityCheckDto Patron()
    {
        const string title = "Patron sayfası";
        var s = patron.GetSettings();
        if (!s.Enabled) return new(title, SecurityLevelDto.Ok, "Kapalı; dışarıya açık kapı yok.");
        if (s.FirewallError is { } e) return new(title, SecurityLevelDto.Danger, e, "Yönetim > Patron Sayfası'nda sayfayı kapatıp yeniden açın.");
        if (s.Locked) return new(title, SecurityLevelDto.Warning, "Çok fazla hatalı şifre denendi, giriş şu an kilitli.", "Siz denemediyseniz Yönetim > Patron Sayfası'ndan şifreyi değiştirin.");
        if (s.Addresses.Count == 0) return new(title, SecurityLevelDto.Info, "Açık ama Tailscale bağlı değil; şu an kimse ulaşamaz.");
        return new(title, SecurityLevelDto.Ok, "Açık; yalnızca Tailscale üzerinden, şifreyle.",
            "Tailscale hesabınızda iki adımlı doğrulama açık olsun, Funnel özelliğini kullanmayın.");
    }

    private async Task<SecurityCheckDto> TelegramAsync()
    {
        const string title = "Telegram";
        var s = await telegram.GetSettingsAsync(CancellationToken.None);
        if (!s.HasToken) return new(title, SecurityLevelDto.Ok, "Kullanılmıyor.");
        return new(title, SecurityLevelDto.Ok, $"Bot anahtarı şifreli saklanıyor; {s.Chats.Count} alıcı. Hancı Telegram'dan komut almaz.",
            s.Chats.Count > 0 ? $"Alıcılar: {string.Join(", ", s.Chats.Select(c => c.Name))}. Tanımadığınız biri varsa Yönetim > Telegram'dan kaldırın." : null);
    }
}
