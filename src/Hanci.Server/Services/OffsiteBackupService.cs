using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Hanci.Server.Services;

/// <summary>
/// Yedeğin Ana PC dışındaki kopyaları: USB / ikinci disk, bulut eşitleme klasörü ve NAS (SFTP).
/// Fidye yazılımına karşı: Ana PC'den hiçbir dış kopya silinmez (NAS'ta hiç silme yapılmaz; USB ve bulutta sadece saklama
/// süresini geçen eski dosyalar). NAS hesabının silme/üzerine yazma yetkisi olmaması önerilir; bağlantı testi bunu dener.
/// Dışarı giden her kopya yedek parolasıyla şifrelenir (<see cref="BackupCrypto"/>). Parolalar Ana PC'de DPAPI ile saklanır.
/// </summary>
public sealed partial class OffsiteBackupService(IServiceScopeFactory scopes, SettingsService settings, ServerPaths paths, ILogger<OffsiteBackupService> logger)
{
    public const string UsbTarget = "USB / ikinci disk", CloudTarget = "Bulut klasörü", SftpTarget = "NAS (SFTP)";
    private const string KPassword = "Offsite.Password", KCloud = "Offsite.CloudFolder", KState = "Offsite.State", KUsb = "Offsite.UsbSeen",
        KSftpOn = "Offsite.Sftp.Enabled", KHost = "Offsite.Sftp.Host", KPort = "Offsite.Sftp.Port", KUser = "Offsite.Sftp.User",
        KSftpPassword = "Offsite.Sftp.Password", KFolder = "Offsite.Sftp.Folder", KFingerprint = "Offsite.Sftp.Fingerprint",
        KCanDelete = "Offsite.Sftp.CanDelete", KCanOverwrite = "Offsite.Sftp.CanOverwrite", KTestedAt = "Offsite.Sftp.TestedAt";
    private static readonly byte[] PasswordEntropy = "Hanci.BackupPassword.v1"u8.ToArray();
    private static readonly byte[] SftpEntropy = "Hanci.Sftp.v1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const string DefaultSftpFolder = "/HanciYedek";

    private readonly SemaphoreSlim _gate = new(1, 1);
    public bool Busy => _gate.CurrentCount == 0;

    // ---------- Ayarlar ----------

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HanciDbContext>().Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith("Offsite.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
    }

    private async Task WriteAsync(IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        foreach (var (key, value) in values)
        {
            var row = await db.Settings.FindAsync([key], ct);
            if (value is null) { if (row is not null) db.Settings.Remove(row); }
            else if (row is null) db.Settings.Add(new Setting { Key = key, Value = value });
            else row.Value = value;
        }
        await db.SaveChangesAsync(ct);
    }

    private sealed record SftpConfig(bool Enabled, string Host, int Port, string User, string Folder, string? Fingerprint);

    private static SftpConfig Sftp(Dictionary<string, string> v) => new(
        v.GetValueOrDefault(KSftpOn) == "1", v.GetValueOrDefault(KHost, ""),
        int.TryParse(v.GetValueOrDefault(KPort), out var p) ? p : 22, v.GetValueOrDefault(KUser, ""),
        v.GetValueOrDefault(KFolder, DefaultSftpFolder), v.GetValueOrDefault(KFingerprint) is { Length: > 0 } f ? f : null);

    private static bool? Bool(Dictionary<string, string> v, string key) => v.GetValueOrDefault(key) switch { "1" => true, "0" => false, _ => null };

    public async Task<OffsiteSettingsDto> GetSettingsAsync(bool isMainPc, CancellationToken ct)
    {
        var v = await ReadAsync(ct);
        var s = Sftp(v);
        var state = State(v);
        var usbFolder = (await settings.GetAsync(SettingKeys.BackupCopyFolder, ct)).Trim();
        OffsiteTargetDto Target(string name, string where) =>
            state.GetValueOrDefault(name) is { } t ? t with { Where = where } : new OffsiteTargetDto(name, where, null, null, null);
        var targets = new List<OffsiteTargetDto>();
        if (usbFolder.Length > 0) targets.Add(Target(UsbTarget, usbFolder));
        if (v.GetValueOrDefault(KCloud) is { Length: > 0 } cloud) targets.Add(Target(CloudTarget, cloud));
        if (s.Enabled) targets.Add(Target(SftpTarget, $"{s.User}@{s.Host}:{s.Port}{s.Folder}"));
        return new OffsiteSettingsDto(
            HasPassword(v), v.GetValueOrDefault(KCloud, ""),
            s.Enabled, s.Host, s.Port, s.User, !string.IsNullOrEmpty(v.GetValueOrDefault(KSftpPassword)), s.Folder,
            s.Fingerprint, Bool(v, KCanDelete), Bool(v, KCanOverwrite),
            DateTimeOffset.TryParse(v.GetValueOrDefault(KTestedAt), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null,
            targets, Busy, isMainPc, UsbRotationText(UsbSeen(v)));
    }

    private static bool HasPassword(Dictionary<string, string> v) => !string.IsNullOrEmpty(v.GetValueOrDefault(KPassword));

    public async Task<string?> GetPasswordAsync(CancellationToken ct) => MachineSecret.Unprotect((await ReadAsync(ct)).GetValueOrDefault(KPassword), PasswordEntropy);

    public async Task SaveSettingsAsync(SaveOffsiteRequest r, CancellationToken ct)
    {
        var v = await ReadAsync(ct);
        var old = Sftp(v);
        var values = new Dictionary<string, string?>();

        if (r.NewPassword is { Length: > 0 } pw)
        {
            if (BackupCrypto.ValidatePassword(pw) is { } err) throw new BusinessException(err);
            values[KPassword] = MachineSecret.Protect(pw, PasswordEntropy);
        }
        var hasPassword = values.ContainsKey(KPassword) || (HasPassword(v) && await GetPasswordAsync(ct) is not null);

        var cloud = r.CloudFolder.Trim().TrimEnd('\\', '/');
        if (cloud.Length > 0)
        {
            if (!SettingsService.IsLocalFolder(cloud))
                throw new BusinessException("Bulut klasörü bu bilgisayarda bir klasör olmalı (örn. C:\\Users\\Ali\\OneDrive\\HanciYedek).");
            if (!hasPassword) throw new BusinessException("Buluta yedek göndermek için önce yedek parolası belirleyin: yedek şifrelenmeden internete çıkmaz.");
        }
        values[KCloud] = cloud.Length > 0 ? cloud : null;

        var host = r.SftpHost.Trim();
        var user = r.SftpUser.Trim();
        var folder = NormalizeRemoteFolder(r.SftpFolder);
        if (r.SftpEnabled)
        {
            if (!HostRx().IsMatch(host)) throw new BusinessException("NAS adresi geçersiz. Örnek: 192.168.1.20 veya nas.local");
            if (r.SftpPort is < 1 or > 65535) throw new BusinessException("Port 1-65535 arasında olmalı (SFTP genelde 22).");
            if (user.Length is 0 or > 100 || user.Any(char.IsWhiteSpace)) throw new BusinessException("NAS kullanıcı adı geçersiz.");
            if (folder is null) throw new BusinessException("NAS klasörü geçersiz. Örnek: /HanciYedek");
            if (!hasPassword) throw new BusinessException("NAS'a yedek göndermek için önce yedek parolası belirleyin.");
            if (r.SftpPassword is not { Length: > 0 } && string.IsNullOrEmpty(v.GetValueOrDefault(KSftpPassword)))
                throw new BusinessException("NAS kullanıcısının şifresini girin.");
        }
        values[KSftpOn] = r.SftpEnabled ? "1" : "0";
        values[KHost] = host;
        values[KPort] = r.SftpPort.ToString(CultureInfo.InvariantCulture);
        values[KUser] = user;
        values[KFolder] = folder ?? DefaultSftpFolder;
        if (r.SftpPassword is { Length: > 0 } sp) values[KSftpPassword] = MachineSecret.Protect(sp, SftpEntropy);
        // Başka bir NAS'a geçildiyse eski kimlik (parmak izi) ve test sonucu geçersiz
        if (!string.Equals(old.Host, host, StringComparison.OrdinalIgnoreCase) || old.Port != r.SftpPort || old.User != user || r.SftpPassword is { Length: > 0 })
        {
            if (!string.Equals(old.Host, host, StringComparison.OrdinalIgnoreCase) || old.Port != r.SftpPort) values[KFingerprint] = null;
            values[KCanDelete] = values[KCanOverwrite] = values[KTestedAt] = null;
        }
        await WriteAsync(values, ct);
    }

    [GeneratedRegex(@"^(?=.{1,253}$)[A-Za-z0-9]([A-Za-z0-9\-\.]*[A-Za-z0-9])?$|^\[?[0-9A-Fa-f:]{2,39}\]?$")]
    private static partial Regex HostRx();

    public static string? NormalizeRemoteFolder(string? folder)
    {
        var f = (folder ?? "").Trim().Replace('\\', '/').TrimEnd('/');
        if (f.Length == 0) return null;
        if (!f.StartsWith('/')) f = "/" + f;
        return f.Length > 200 || f.Contains("..") || f.Any(c => char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') ? null : f;
    }

    // ---------- Bulut klasörleri ----------

    /// <summary>
    /// Bu bilgisayardaki kullanıcı klasörlerinde bulut eşitleme klasörlerini arar. Google Drive "akış" modunda sanal sürücü
    /// (G:) kullanır; o sürücüyü sadece oturum açan kullanıcı görür, Hancı servisi göremez: "Dosyaları yansıt" seçilmeli.
    /// </summary>
    public static IReadOnlyList<CloudFolderDto> FindCloudFolders(string? usersRoot = null)
    {
        usersRoot ??= Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "Users");
        var found = new List<CloudFolderDto>();
        string[] skip = ["Public", "Default", "Default User", "All Users"];
        try
        {
            foreach (var profile in Directory.EnumerateDirectories(usersRoot))
            {
                if (skip.Contains(Path.GetFileName(profile), StringComparer.OrdinalIgnoreCase)) continue;
                IEnumerable<string> dirs;
                try { dirs = Directory.EnumerateDirectories(profile).ToList(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var dir in dirs)
                {
                    var name = Path.GetFileName(dir);
                    var provider = name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ? "OneDrive"
                        : name.StartsWith("YandexDisk", StringComparison.OrdinalIgnoreCase) ? "Yandex Disk"
                        : name is "My Drive" or "Drive'ım" or "Google Drive" ? "Google Drive"
                        : name.StartsWith("Dropbox", StringComparison.OrdinalIgnoreCase) ? "Dropbox"
                        : null;
                    if (provider is not null) found.Add(new CloudFolderDto($"{provider} ({Path.GetFileName(profile)})", Path.Combine(dir, "HanciYedek")));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found;
    }

    // ---------- Gönderim ----------

    /// <summary>Yeni yedeği arka planda dış hedeflere gönderir (yedekleme ekranı beklemez).</summary>
    public void Queue(string backupFile) => _ = Task.Run(async () =>
    {
        try { await SendAsync(backupFile, CancellationToken.None); }
        catch (Exception ex) { logger.LogError(ex, "Dış yedek gönderilemedi."); }
    });

    public async Task SendAsync(string backupFile, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        string? encrypted = null;
        try
        {
            var v = await ReadAsync(ct);
            var usb = (await settings.GetAsync(SettingKeys.BackupCopyFolder, ct)).Trim();
            var cloud = v.GetValueOrDefault(KCloud, "");
            var sftp = Sftp(v);
            if (usb.Length == 0 && cloud.Length == 0 && !sftp.Enabled) return;

            var password = MachineSecret.Unprotect(v.GetValueOrDefault(KPassword), PasswordEntropy);
            var state = State(v);
            if (password is not null)
            {
                var temp = Path.Combine(paths.DataFolder, "DisYedek");
                Directory.CreateDirectory(temp);
                foreach (var old in Directory.EnumerateFiles(temp)) TryDelete(old);
                encrypted = Path.Combine(temp, Path.GetFileNameWithoutExtension(backupFile) + BackupCrypto.Extension);
                await using (var src = File.OpenRead(backupFile))
                await using (var dst = File.Create(encrypted))
                    await BackupCrypto.EncryptAsync(src, dst, password, ct);
            }
            else if (HasPassword(v))
            {
                // Parola bu bilgisayarda açılamıyor (başka bilgisayardan taşınmış veritabanı): şifresiz göndermek yerine dur
                const string err = "Yedek parolası bu bilgisayarda açılamadı. Yönetim > Yedek Koruma'dan parolayı yeniden girin.";
                foreach (var t in new[] { UsbTarget, CloudTarget, SftpTarget }) state[t] = Fail(state, t, err);
                await SaveStateAsync(state, ct);
                return;
            }

            if (usb.Length > 0)
                state[UsbTarget] = await RunTarget(state, UsbTarget, async () =>
                {
                    if (!SettingsService.IsLocalFolder(usb)) throw new BusinessException($"{usb} bu bilgisayarda bir klasör değil. USB bellek veya ikinci disk seçin.");
                    var file = await CopyToFolderAsync(encrypted ?? backupFile, usb, ct);
                    await RememberUsbAsync(usb, ct);
                    return file;
                });
            if (cloud.Length > 0)
                state[CloudTarget] = await RunTarget(state, CloudTarget, () => encrypted is null
                    ? throw new BusinessException("Yedek parolası yok: şifresiz yedek buluta gönderilmez.")
                    : CopyToFolderAsync(encrypted, cloud, ct));
            if (sftp.Enabled)
                state[SftpTarget] = await RunTarget(state, SftpTarget, () => encrypted is null
                    ? throw new BusinessException("Yedek parolası yok: şifresiz yedek NAS'a gönderilmez.")
                    : UploadAsync(v, sftp, encrypted, ct));
            await SaveStateAsync(state, ct);
        }
        finally
        {
            if (encrypted is not null) TryDelete(encrypted);
            _gate.Release();
        }
    }

    private async Task<OffsiteTargetDto> RunTarget(Dictionary<string, OffsiteTargetDto> state, string name, Func<Task<string>> action)
    {
        try
        {
            var file = await action();
            logger.LogInformation("Dış yedek ({Target}): {File}", name, file);
            return new OffsiteTargetDto(name, "", DateTimeOffset.Now, null, file);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Dış yedek gönderilemedi ({Target}): {Error}", name, ex.Message);
            return Fail(state, name, ex is BusinessException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static OffsiteTargetDto Fail(Dictionary<string, OffsiteTargetDto> state, string name, string error) =>
        (state.GetValueOrDefault(name) ?? new OffsiteTargetDto(name, "", null, null, null)) with { LastError = error };

    private async Task<string> CopyToFolderAsync(string file, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var dest = Path.Combine(folder, Path.GetFileName(file));
        var temp = dest + ".kopyalaniyor";
        await using (var src = File.OpenRead(file))
        await using (var dst = File.Create(temp))
            await src.CopyToAsync(dst, ct);
        File.Move(temp, dest, overwrite: true);
        if (new FileInfo(dest).Length != new FileInfo(file).Length) throw new IOException("Kopya eksik yazıldı.");
        await CleanupAsync(folder, ct);
        return dest;
    }

    /// <summary>Saklama süresini geçmiş Hancı yedekleri (sadece bizim dosyalarımız) silinir.</summary>
    private async Task CleanupAsync(string folder, CancellationToken ct)
    {
        var keepDays = (int)await settings.GetDecimalAsync(SettingKeys.BackupKeepDays, ct);
        if (keepDays <= 0) return;
        var limit = DateTime.Now.AddDays(-keepDays);
        foreach (var f in Directory.EnumerateFiles(folder, "hanci-*.*").Select(f => new FileInfo(f))
                     .Where(f => (f.Extension is ".backup" or BackupCrypto.Extension) && f.LastWriteTime < limit))
            TryDelete(f.FullName);
    }

    // ---------- NAS (SFTP) ----------

    private SftpClient Connect(SftpConfig s, string password, Action<string> fingerprint, out Func<bool> mismatch)
    {
        var keyboard = new KeyboardInteractiveAuthenticationMethod(s.User);
        keyboard.AuthenticationPrompt += (_, e) => { foreach (var p in e.Prompts) p.Response = password; };
        var info = new Renci.SshNet.ConnectionInfo(s.Host, s.Port, s.User, new PasswordAuthenticationMethod(s.User, password), keyboard)
        {
            Timeout = TimeSpan.FromSeconds(20),
        };
        var client = new SftpClient(info) { OperationTimeout = TimeSpan.FromMinutes(2) };
        var wrong = false;
        client.HostKeyReceived += (_, e) =>
        {
            var fp = "SHA256:" + e.FingerPrintSHA256;
            fingerprint(fp);
            // İlk bağlantıda NAS'ın kimliği kaydedilir; sonra değişirse bağlanılmaz (araya giren sahte sunucu)
            e.CanTrust = s.Fingerprint is null || s.Fingerprint == fp;
            wrong = !e.CanTrust;
        };
        mismatch = () => wrong;
        return client;
    }

    private static string Describe(Exception ex, bool mismatch) => mismatch
        ? "NAS'ın kimliği (parmak izi) değişti! NAS sıfırlanmadıysa ağda araya giren biri olabilir; bağlanılmadı. NAS'ı siz değiştirdiyseniz \"Kimliği Sıfırla\"ya basıp tekrar test edin."
        : ex switch
        {
            SshAuthenticationException => "NAS kullanıcı adı veya şifresi yanlış.",
            SshOperationTimeoutException or System.Net.Sockets.SocketException => "NAS'a ulaşılamadı. Adresi, portu ve NAS'ta SFTP'nin açık olduğunu kontrol edin.",
            SftpPermissionDeniedException => "NAS bu klasöre yazma izni vermedi.",
            SftpPathNotFoundException => "NAS'ta klasör bulunamadı.",
            _ => ex.Message,
        };

    private async Task<string> UploadAsync(Dictionary<string, string> v, SftpConfig s, string file, CancellationToken ct)
    {
        if (s.Fingerprint is null) throw new BusinessException("NAS bağlantısı henüz test edilmedi. Yönetim > Yedek Koruma'dan \"Bağlantıyı Test Et\"e basın.");
        var password = MachineSecret.Unprotect(v.GetValueOrDefault(KSftpPassword), SftpEntropy)
                       ?? throw new BusinessException("NAS şifresi bu bilgisayarda açılamadı; yeniden girin.");
        using var client = Connect(s, password, _ => { }, out var mismatch);
        try
        {
            await client.ConnectAsync(ct);
            var remote = s.Folder + "/" + Path.GetFileName(file);
            await using (var src = File.OpenRead(file))
                await client.UploadFileAsync(src, remote, ct);
            var size = (await client.GetAttributesAsync(remote, ct)).Size;
            if (size != new FileInfo(file).Length) throw new BusinessException($"NAS'taki dosya eksik ({size} bayt).");
            return remote;
        }
        catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or SftpPermissionDeniedException)
        {
            throw new BusinessException(Describe(ex, mismatch()));
        }
        finally { if (client.IsConnected) client.Disconnect(); }
    }

    /// <summary>
    /// Bağlanır, NAS'ın kimliğini kaydeder, küçük bir deneme dosyası yazar; sonra aynı dosyanın üzerine yazmayı ve silmeyi dener.
    /// İkisi de reddedilmeliyse hesap doğru ayarlanmıştır (fidye yazılımı Ana PC'den eski yedeklere dokunamaz).
    /// </summary>
    public async Task<string> TestSftpAsync(CancellationToken ct)
    {
        var v = await ReadAsync(ct);
        var s = Sftp(v);
        if (s.Host.Length == 0) throw new BusinessException("Önce NAS adresini, kullanıcı adını ve şifresini girip Kaydet'e basın.");
        var password = MachineSecret.Unprotect(v.GetValueOrDefault(KSftpPassword), SftpEntropy)
                       ?? throw new BusinessException("NAS şifresi kayıtlı değil; girip Kaydet'e basın.");
        string? seen = null;
        using var client = Connect(s, password, fp => seen = fp, out var mismatch);
        bool? canOverwrite = null, canDelete = null;
        string name;
        try
        {
            await client.ConnectAsync(ct);
            if (!await client.ExistsAsync(s.Folder, ct))
            {
                try { await client.CreateDirectoryAsync(s.Folder, ct); }
                catch (SshException) { throw new BusinessException($"NAS'ta {s.Folder} klasörü yok ve oluşturulamadı. NAS'ta bu klasörü açıp kullanıcıya yazma izni verin."); }
            }
            name = $"{s.Folder}/hanci-baglanti-testi-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
            var text = Encoding.UTF8.GetBytes($"Hancı bağlantı testi {DateTimeOffset.Now:O}\r\nBu dosya silinemiyorsa NAS doğru ayarlanmıştır; elle silebilirsiniz.\r\n");
            using (var ms = new MemoryStream(text)) await client.UploadFileAsync(ms, name, ct);
            try
            {
                using var ms2 = new MemoryStream("x"u8.ToArray());
                await Task.Run(() => client.UploadFile(ms2, name, canOverride: true), ct);
                canOverwrite = true;
            }
            catch (SftpPermissionDeniedException) { canOverwrite = false; }
            try { await client.DeleteFileAsync(name, ct); canDelete = true; }
            catch (SftpPermissionDeniedException) { canDelete = false; }
        }
        catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException)
        {
            throw new BusinessException(Describe(ex, mismatch()));
        }
        finally { if (client.IsConnected) client.Disconnect(); }

        await WriteAsync(new Dictionary<string, string?>
        {
            [KFingerprint] = s.Fingerprint ?? seen,
            [KCanDelete] = canDelete is { } d ? (d ? "1" : "0") : null,
            [KCanOverwrite] = canOverwrite is { } o ? (o ? "1" : "0") : null,
            [KTestedAt] = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
        }, ct);

        var sb = new StringBuilder("Bağlantı çalışıyor, deneme dosyası yazıldı.");
        if (s.Fingerprint is null) sb.Append(" NAS'ın kimliği kaydedildi.");
        sb.Append(canDelete == true
            ? " ⚠ Ama bu hesap dosya SİLEBİLİYOR: Ana PC'ye bulaşan fidye yazılımı NAS'taki yedekleri de silebilir. NAS'ta bu kullanıcının silme iznini kaldırın ve anlık görüntüyü (snapshot) açın."
            : canOverwrite == true
            ? " ✔ Hesap dosya silemiyor. ℹ Üzerine yazabiliyor: NAS'ta anlık görüntü (snapshot) açıksa eski hâller korunur; mutlaka açın. (Deneme dosyası NAS'ta kaldı; elle silebilirsiniz.)"
            : " ✔ Hesap dosya silemiyor ve üzerine yazamıyor: doğru ayarlanmış. (Deneme dosyası NAS'ta kaldı; elle silebilirsiniz.)");
        return sb.ToString();
    }

    public Task ResetFingerprintAsync(CancellationToken ct) =>
        WriteAsync(new Dictionary<string, string?> { [KFingerprint] = null, [KCanDelete] = null, [KCanOverwrite] = null, [KTestedAt] = null }, ct);

    // ---------- Durum ----------

    private static Dictionary<string, OffsiteTargetDto> State(Dictionary<string, string> v)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, OffsiteTargetDto>>(v.GetValueOrDefault(KState, "{}"), Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private Task SaveStateAsync(Dictionary<string, OffsiteTargetDto> state, CancellationToken ct) =>
        WriteAsync(new Dictionary<string, string?> { [KState] = JsonSerializer.Serialize(state, Json) }, ct);

    public async Task<OffsiteTargetDto?> GetTargetAsync(string name, CancellationToken ct) => State(await ReadAsync(ct)).GetValueOrDefault(name);

    // ---------- USB dönüşümü ----------

    public sealed record UsbSeenDto(DateTimeOffset First, DateTimeOffset Last);

    private static Dictionary<string, UsbSeenDto> UsbSeen(Dictionary<string, string> v)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, UsbSeenDto>>(v.GetValueOrDefault(KUsb, "{}"), Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task<Dictionary<string, UsbSeenDto>> GetUsbSeenAsync(CancellationToken ct) => UsbSeen(await ReadAsync(ct));

    private async Task RememberUsbAsync(string folder, CancellationToken ct)
    {
        if (VolumeSerial(folder) is not { } serial) return;
        var seen = UsbSeen(await ReadAsync(ct));
        var now = DateTimeOffset.Now;
        seen[serial] = seen.TryGetValue(serial, out var s) ? s with { Last = now } : new UsbSeenDto(now, now);
        // Uzun süredir görülmeyen diskler unutulsun
        foreach (var old in seen.Where(kv => now - kv.Value.Last > TimeSpan.FromDays(120)).Select(kv => kv.Key).ToList()) seen.Remove(old);
        await WriteAsync(new Dictionary<string, string?> { [KUsb] = JsonSerializer.Serialize(seen, Json) }, ct);
    }

    /// <summary>
    /// Tek USB sürekli takılı kalırsa fidye yazılımı onu da şifreler. İki disk dönüşümlü kullanılmalı (biri hep dışarıda).
    /// null: sorun yok. Dolu: uyarı metni.
    /// </summary>
    public static string? UsbRotationWarning(IReadOnlyDictionary<string, UsbSeenDto> seen, DateTimeOffset now)
    {
        if (seen.Count == 0) return null;
        var recent = seen.Values.Where(s => now - s.Last < TimeSpan.FromDays(14)).ToList();
        var first = seen.Values.Min(s => s.First);
        if (now - first < TimeSpan.FromDays(7)) return null;
        if (recent.Count >= 2) return null;
        var current = seen.Values.MaxBy(s => s.Last)!;
        return now - current.First > TimeSpan.FromDays(7)
            ? $"Son {(int)(now - current.First).TotalDays} gündür hep aynı disk takılı. Fidye yazılımı takılı diski de şifreler: iki disk alıp haftada bir değiştirin, biri hep evde dursun."
            : null;
    }

    private static List<string> UsbRotationText(Dictionary<string, UsbSeenDto> seen) =>
        seen.OrderByDescending(kv => kv.Value.Last)
            .Select(kv => $"Disk {kv.Key}: ilk {kv.Value.First.ToLocalTime():dd.MM.yyyy}, son kopya {kv.Value.Last.ToLocalTime():dd.MM.yyyy HH:mm}").ToList();

    private static string? VolumeSerial(string folder)
    {
        if (!OperatingSystem.IsWindows() || Path.GetPathRoot(folder) is not { Length: > 0 } root) return null;
        return GetVolumeInformationW(root, IntPtr.Zero, 0, out var serial, out _, out _, IntPtr.Zero, 0)
            ? $"{serial >> 16:X4}-{serial & 0xFFFF:X4}" : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumeInformationW(string root, IntPtr name, int nameSize, out uint serial, out uint maxComponent, out uint flags, IntPtr fs, int fsSize);

    private void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Silinemedi: {File}", file); }
    }
}
