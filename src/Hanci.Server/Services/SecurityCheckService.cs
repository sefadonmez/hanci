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
public sealed class SecurityCheckService(HanciDbContext db, BackupService backup, OffsiteBackupService offsite, UpdateService updates, PatronService patron,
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
        await Add(BackupEncryptionAsync, "Yedek şifreleme");
        await Add(OffsiteCopiesAsync, "Dış yedek kopyaları");
        await Add(RansomwareAsync, "Fidye yazılımına karşı yedek");
        await Add(() => Task.FromResult(Firewall()), "Windows güvenlik duvarı");
        await Add(() => Task.FromResult(RemoteDesktop()), "Uzak Masaüstü");
        await Add(DatabaseAsync, "Veritabanı erişimi");
        await Add(UpdateAsync, "Hancı sürümü");
        await Add(() => Task.FromResult(AutoLogon()), "Otomatik Windows oturumu");
        await Add(() => Task.FromResult(Defender()), "Virüs koruması");
        await Add(() => Task.FromResult(Smb1()), "Eski dosya paylaşımı (SMB1)");
        await Add(DevicesAsync, "Cihazlar");
        await Add(() => Task.FromResult(Tailscale()), "Tailscale");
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

    private async Task<SecurityCheckDto> BackupEncryptionAsync()
    {
        const string title = "Yedek şifreleme";
        var o = await offsite.GetSettingsAsync(true, CancellationToken.None);
        if (o.HasPassword && await offsite.GetPasswordAsync(CancellationToken.None) is null)
            return new(title, SecurityLevelDto.Danger, "Yedek parolası bu bilgisayarda açılamıyor: dış kopyalar gönderilmiyor.",
                "Yönetim > Yedek Koruma'dan yedek parolasını yeniden girin.");
        if (o.HasPassword)
            return new(title, SecurityLevelDto.Ok, "Dışarı giden yedekler parolayla şifreleniyor.",
                "Parolayı Ana PC'den ayrı bir yerde (kâğıtta, kasada) saklayın: Ana PC giderse yedeği açmak için gerekir.");
        return new(title, o.Targets.Count > 0 ? SecurityLevelDto.Warning : SecurityLevelDto.Info,
            o.Targets.Count > 0 ? "USB / ikinci diske giden yedek şifresiz: disk kaybolursa veya çalınırsa müşteri bilgileri okunabilir." : "Yedek parolası belirlenmemiş.",
            "Yönetim > Yedek Koruma'dan bir yedek parolası belirleyin (bulut ve NAS için zorunlu).");
    }

    private async Task<SecurityCheckDto> OffsiteCopiesAsync()
    {
        const string title = "Dış yedek kopyaları";
        var o = await offsite.GetSettingsAsync(true, CancellationToken.None);
        if (o.Targets.Count == 0)
            return new(title, SecurityLevelDto.Warning, "Yedekler sadece bu bilgisayarın diskinde.",
                "Disk bozulursa, bilgisayar çalınırsa veya fidye yazılımı bulaşırsa yedek de gider. Yönetim > Yedek Koruma'dan NAS, bulut klasörü veya USB disk ekleyin.");
        var failed = o.Targets.Where(t => t.LastError is not null).ToList();
        if (failed.Count > 0)
            return new(title, SecurityLevelDto.Danger, string.Join(" ", failed.Select(t => $"{t.Name}: {t.LastError}")),
                "Yönetim > Yedek Koruma'dan hedefi kontrol edin (USB takılı mı, NAS açık mı).");
        var stale = o.Targets.Where(t => t.LastAt is null || DateTimeOffset.Now - t.LastAt > TimeSpan.FromDays(3)).ToList();
        if (stale.Count > 0)
            return new(title, SecurityLevelDto.Warning,
                string.Join(" ", stale.Select(t => t.LastAt is { } at ? $"{t.Name}: son kopya {(int)(DateTimeOffset.Now - at).TotalDays} gün önce." : $"{t.Name}: henüz kopya gönderilmedi.")),
                "Yönetim > Ayarlar'dan \"Şimdi Yedekle\"ye basıp sonucu Yedek Koruma'da kontrol edin.");
        return new(title, SecurityLevelDto.Ok, string.Join(" · ", o.Targets.Select(t => $"{t.Name}: {t.LastAt!.Value.ToLocalTime():dd.MM HH:mm}")));
    }

    /// <summary>
    /// Fidye yazılımı Ana PC'nin yazabildiği her yeri (takılı USB dahil) şifreleyebilir. Korur: silme/üzerine yazma yetkisi olmayan
    /// NAS hesabı, eski sürümleri saklayan bulut, dönüşümlü (hep biri dışarıda) USB disk.
    /// </summary>
    private async Task<SecurityCheckDto> RansomwareAsync()
    {
        const string title = "Fidye yazılımına karşı yedek";
        var o = await offsite.GetSettingsAsync(true, CancellationToken.None);
        var usbWarning = OffsiteBackupService.UsbRotationWarning(await offsite.GetUsbSeenAsync(CancellationToken.None), DateTimeOffset.Now);
        if (o.SftpEnabled && o.SftpTestedAt is null)
            return new(title, SecurityLevelDto.Warning, "NAS ayarlı ama bağlantısı test edilmedi.", "Yönetim > Yedek Koruma > \"Bağlantıyı Test Et\".");
        if (o.SftpEnabled && o.SftpCanDelete == true)
            return new(title, SecurityLevelDto.Warning, "NAS hesabı dosya silebiliyor: Ana PC'ye bulaşan fidye yazılımı NAS'taki yedekleri de silebilir.",
                "NAS'ta Hancı kullanıcısının silme iznini kaldırın, anlık görüntüyü (snapshot) açın, sonra tekrar test edin. Rehber: Yönetim > Yedek Koruma > NAS nasıl kurulur.");
        if (o.SftpEnabled)
            return new(title, SecurityLevelDto.Ok,
                (o.SftpCanOverwrite == true ? "NAS hesabı dosya silemiyor (üzerine yazabiliyor: eski hâlleri anlık görüntü korur)." : "NAS hesabı dosya silemiyor ve üzerine yazamıyor: eski yedeklere Ana PC'den dokunulamaz.")
                + (usbWarning is null ? "" : " " + usbWarning),
                "NAS'ta anlık görüntü (snapshot) açık olsun: Ana PC'nin ulaşamadığı ikinci kilit.");
        if (o.CloudFolder.Length > 0)
            return new(title, usbWarning is null ? SecurityLevelDto.Info : SecurityLevelDto.Warning,
                "Bulut klasörü var: fidye yazılımı dosyaları şifrelerse bulut da şifreli hâlini alır, ama OneDrive / Google Drive / Yandex eski sürümleri bir süre saklar." + (usbWarning is null ? "" : " " + usbWarning),
                "Daha sağlam koruma: silme yetkisi olmayan bir NAS hesabı veya dönüşümlü iki USB disk.");
        if (o.Targets.Count > 0)
            return new(title, usbWarning is null ? SecurityLevelDto.Info : SecurityLevelDto.Warning,
                usbWarning ?? "Sadece USB / ikinci disk var. Takılı duran disk de şifrelenebilir.",
                "İki USB disk alıp haftada bir değiştirin, biri hep evde dursun. Ya da silme yetkisi olmayan bir NAS hesabı ekleyin.");
        return new(title, SecurityLevelDto.Warning, "Ana PC dışında hiç yedek yok.", "Yönetim > Yedek Koruma'dan en az bir dış yedek ekleyin.");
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

    /// <summary>Windows açılışta şifre sormadan oturum açıyor ve şifre kayıt defterinde AÇIK yazılı mı? (Değerin kendisi okunmaz.)</summary>
    private static SecurityCheckDto AutoLogon()
    {
        const string title = "Otomatik Windows oturumu";
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
        var auto = Registry.GetValue(key, "AutoAdminLogon", null) as string == "1";
        var storedPassword = Registry.GetValue(key, "DefaultPassword", null) is string { Length: > 0 };
        if (auto && storedPassword)
            return new(title, SecurityLevelDto.Warning, "Windows açılışta şifre sormadan oturum açıyor ve şifre kayıt defterinde açık yazılı duruyor.",
                "Bu bilgisayara erişen herkes Windows şifresini okuyabilir. Otomatik oturum gerekiyorsa Microsoft'un Autologon aracıyla şifreyi şifreli saklayın.");
        return auto
            ? new(title, SecurityLevelDto.Info, "Windows açılışta şifre sormadan oturum açıyor (kasa bilgisayarlarında yaygın).",
                "Bilgisayar herkesin ulaşabileceği bir yerdeyse ekran kilidini (Windows + L) alışkanlık edinin.")
            : new(title, SecurityLevelDto.Ok, "Kapalı.");
    }

    /// <summary>
    /// Windows Güvenlik Merkezi'ne kayıtlı antivirüsler (Kaspersky, ESET, Defender...). productState: 12-15. bitler
    /// 0 kapalı, 1 açık, 2 askıya alınmış, 3 süresi dolmuş; 4-7. bitler 0 değilse virüs tanımları eski.
    /// </summary>
    public static (string State, bool On, bool Outdated) DecodeAvState(uint productState)
    {
        var s = (productState >> 12) & 0xF;
        return (s switch { 1 => "açık", 2 => "askıya alınmış", 3 => "süresi dolmuş", _ => "kapalı" }, s == 1, ((productState >> 4) & 0xF) != 0);
    }

    private static SecurityCheckDto Defender()
    {
        const string title = "Virüs koruması";
        try
        {
            using var searcher = new System.Management.ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct");
            var products = searcher.Get().Cast<System.Management.ManagementBaseObject>()
                .Select(o => (Name: o["displayName"]?.ToString() ?? "?", Av: DecodeAvState(Convert.ToUInt32(o["productState"] ?? 0u))))
                .ToList();
            if (products.Count > 0)
            {
                var on = products.Where(p => p.Av.On).ToList();
                if (on.Count == 0)
                    return new(title, SecurityLevelDto.Warning,
                        "Açık bir virüs koruması görünmüyor: " + string.Join(", ", products.Select(p => $"{p.Name} ({p.Av.State})")) + ".",
                        "Antivirüs programınızı açıp korumanın açık ve lisansının geçerli olduğuna bakın. Antivirüs yoksa Windows Güvenliği'nden Defender'ı açın.");
                if (on.Any(p => p.Av.Outdated))
                    return new(title, SecurityLevelDto.Warning, $"{string.Join(", ", on.Select(p => p.Name))} açık ama virüs tanımları güncel değil.",
                        "Antivirüs programından güncellemeyi başlatın; bilgisayarın internete bağlı olduğundan emin olun.");
                return new(title, SecurityLevelDto.Ok, $"Açık: {string.Join(", ", on.Select(p => p.Name))}.");
            }
        }
        catch (Exception ex) when (ex is System.Management.ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Windows Server sürümlerinde Güvenlik Merkezi yok: aşağıdaki Defender ayarına bakılır
        }
        var off = ReadDword(@"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring")
                  ?? ReadDword(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring");
        var disabled = ReadDword(@"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware");
        return off == 1 || disabled == 1
            ? new(title, SecurityLevelDto.Warning, "Windows Defender gerçek zamanlı koruması kapalı.",
                "Başka bir antivirüs kullanıyorsanız sorun değil. Kullanmıyorsanız Windows Güvenliği > Virüs ve tehdit koruması'ndan açın.")
            : new(title, SecurityLevelDto.Ok, "Windows Defender gerçek zamanlı koruması kapatılmamış.");
    }

    /// <summary>SMB1: WannaCry gibi fidye yazılımlarının yayıldığı eski dosya paylaşım protokolü.</summary>
    private static SecurityCheckDto Smb1()
    {
        const string title = "Eski dosya paylaşımı (SMB1)";
        // Sunucu tarafı (asıl tehlike): Windows 10 1709'dan beri varsayılan kapalı; açıkça 1 yazılmışsa açıktır
        var server = ReadDword(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1") == 1;
        var client = ReadDword(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") is 2 or 3;
        if (server)
            return new(title, SecurityLevelDto.Warning, "Eski SMB1 dosya paylaşımı bu bilgisayarda açık (başkaları bu yolla bağlanabilir).",
                "WannaCry gibi fidye yazılımları bu yolla yayıldı. Denetim Masası > Windows özelliklerini aç/kapat > \"SMB 1.0/CIFS Dosya Paylaşımı Desteği\" işaretini kaldırın.");
        if (client)
            return new(title, SecurityLevelDto.Info, "SMB1 paylaşım sunucusu kapalı; sadece eski cihazlara bağlanmak için kullanılan SMB1 istemcisi kurulu.",
                "Çok eski bir ağ diski veya yazıcıya bağlanmıyorsanız Windows özelliklerinden \"SMB 1.0/CIFS İstemcisi\"ni de kaldırabilirsiniz.");
        return new(title, SecurityLevelDto.Ok, "Kapalı.");
    }

    private async Task<SecurityCheckDto> DevicesAsync()
    {
        const string title = "Cihazlar";
        var list = await db.Terminals.AsNoTracking().Where(t => t.DeletedAt == null)
            .Select(t => new { t.Name, Pending = t.ApprovedAt == null, t.IsActive }).ToListAsync();
        var pending = list.Where(t => t.Pending).Select(t => t.Name).ToList();
        if (pending.Count > 0)
            return new(title, SecurityLevelDto.Warning, $"Onay bekleyen cihaz: {string.Join(", ", pending)}.",
                "Tanıdığınız bir bilgisayarsa Yönetim > Yazıcı ve Cihazlar'dan onaylayın; tanımıyorsanız silin. Onaysız cihazdan giriş yapılamaz.");
        return new(title, SecurityLevelDto.Ok, $"{list.Count(t => t.IsActive)} onaylı cihaz; yeni cihazlar yönetici onayı olmadan giriş yapamaz.");
    }

    private static SecurityCheckDto Tailscale()
    {
        const string title = "Tailscale";
        var ts = TailscaleCli.Read();
        if (!ts.Installed) return new(title, SecurityLevelDto.Ok, "Kurulu değil.");
        if (ts.Funnel)
            return new(title, SecurityLevelDto.Danger, "Tailscale Funnel açık: bu bilgisayarın bir kısmı İNTERNETE açılmış.",
                "Hancı bunu gerektirmez. Kapatmak için yönetici komut isteminde: tailscale funnel reset");
        if (ts.Serve)
            return new(title, SecurityLevelDto.Warning, "Tailscale Serve açık: bir port Tailscale ağınıza paylaşılmış.",
                "Siz açmadıysanız kapatın: tailscale serve reset");
        return new(title, SecurityLevelDto.Ok, ts.Running ? $"Bağlı{(ts.Name is null ? "" : $" ({ts.Name})")}; Funnel ve Serve kapalı." : "Kurulu, bağlı değil.",
            ts.Running ? "Tailscale hesabınızda iki adımlı doğrulama açık olsun; login.tailscale.com > Machines'te tanımadığınız cihaz varsa silin." : null);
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
