using System.Diagnostics;
using System.Text.Json;
using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hanci.Server.Services;

/// <summary>
/// Ana PC güncellemesi.
/// Kontrol: günde bir kez (veya yönetici isteyince) güncelleme adresindeki surum.json okunur; imzası doğrulanır.
/// Yeni sürüm varsa kurulum dosyası arka planda indirilir ve SHA-256 özeti kontrol edilir.
/// Kurulum: yönetici "Şimdi" der ya da gün sonunu bekler. Önce veritabanı yedeklenir, sonra Güncelleyici
/// kurulumu sessiz çalıştırır; yeni sürüm açılmazsa yedeği ve eski sürümü geri yükler.
/// </summary>
public sealed class UpdateService(
    IConfiguration config, SettingsService settings, BackupService backup, ServerPaths paths,
    Notifier notifier, IServiceScopeFactory scopes, ILogger<UpdateService> logger)
{
    private static readonly HttpClient Http = CreateHttp();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string CurrentVersion { get; } = AppVersion.Of(typeof(UpdateService).Assembly);

    private string Folder => Path.Combine(paths.DataFolder, "Guncelleme");
    private string Packages => Path.Combine(Folder, "paketler");
    /// <summary>Kurulum programı kendini buraya kopyalar: güncelleme başarısız olursa eski sürüm buradan kurulur.</summary>
    private string Setups => Path.Combine(Folder, "kurulum");
    private string ResultFile => Path.Combine(Folder, "sonuc.json");
    private string LastResultFile => Path.Combine(Folder, "son-sonuc.json");
    private string ScheduleFile => Path.Combine(Folder, "gun-sonunda.txt");

    private ReleaseManifest? _available;
    private string? _availableFile;
    private DateTimeOffset? _lastCheckAt;
    private string? _checkError;
    private int _percent;
    private UpdateResult? _lastResult;

    public UpdatePhaseDto Phase { get; private set; }
    /// <summary>Kurulum başladı: veritabanına yazan istekler reddedilir (yedekten sonra veri kaybolmasın).</summary>
    public bool IsInstalling => Phase == UpdatePhaseDto.Installing;

    /// <summary>Kurulum programıyla kurulmuş Ana PC mi? (Geliştirme ortamında güncelleyici yoktur.)</summary>
    private static string UpdaterPath => Path.Combine(AppContext.BaseDirectory, UpdateFiles.UpdaterExe);
    public static bool CanInstall => File.Exists(UpdaterPath);

    // ── Durum ─────────────────────────────────────────────────────

    public async Task<UpdateStatusDto> GetStatusAsync(CancellationToken ct)
    {
        int open;
        await using (var scope = scopes.CreateAsyncScope())
            open = await scope.ServiceProvider.GetRequiredService<HanciDbContext>().Checks.CountAsync(c => c.Status == CheckStatus.Open, ct);
        var a = _available;
        return new UpdateStatusDto(
            CurrentVersion, await settings.GetAsync(SettingKeys.UpdateUrl, ct), _lastCheckAt, _checkError,
            a is null ? null : new ReleaseInfoDto(a.Version, a.Date, a.Notes, a.Size),
            Phase, _percent, File.Exists(ScheduleFile),
            _lastResult?.Message, _lastResult?.Ok ?? false, _lastResult?.At, open, CanInstall);
    }

    /// <summary>
    /// Güncelleyici, yeni sunucunun açıldığını gördükten sonra sonucu yazar: sunucu bu dosyayı düzenli aralıklarla arar,
    /// bulunca işlem kaydına geçirir ve artık gerekmeyen kurulum dosyalarını siler (kurulum programı o sırada kapanmış olur).
    /// </summary>
    public async Task ProcessResultAsync(CancellationToken ct)
    {
        try
        {
            if (_lastResult is null && File.Exists(LastResultFile))
                _lastResult = JsonSerializer.Deserialize<UpdateResult>(await File.ReadAllBytesAsync(LastResultFile, ct), UpdateFiles.Json);
            if (File.Exists(ResultFile))
            {
                var result = JsonSerializer.Deserialize<UpdateResult>(await File.ReadAllBytesAsync(ResultFile, ct), UpdateFiles.Json);
                File.Move(ResultFile, LastResultFile, overwrite: true);
                if (result is not null)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
                    scope.ServiceProvider.GetRequiredService<AuditService>()
                        .Log(result.Ok ? "Update.Completed" : "Update.Failed", "Update", null, new { result.From, result.To, result.Message });
                    await db.SaveChangesAsync(ct);
                    // Plan tek seferlik: başarısız sürüm her gün sonunda tekrar denenmesin (yönetici isterse elle dener)
                    File.Delete(ScheduleFile);
                    _lastResult = result;
                }
                Cleanup();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Güncelleme sonucu okunamadı.");
        }
    }

    private void Cleanup()
    {
        try
        {
            // Sadece bu sürümün kurulum dosyası kalsın (bir sonraki güncellemede geri dönüş için); eski paketler silinsin.
            foreach (var f in Directory.Exists(Setups) ? Directory.GetFiles(Setups, "*.exe") : [])
                if (!f.EndsWith($"-{CurrentVersion}.exe", StringComparison.OrdinalIgnoreCase)) TryDelete(f);
            // İndirilmiş ama kurulmamış (daha yeni) paket kalsın; kurulmuş/eski olanlar ve yarım indirmeler silinsin.
            foreach (var f in Directory.Exists(Packages) ? Directory.GetFiles(Packages) : [])
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var version = name.StartsWith("Hanci-Kurulum-", StringComparison.OrdinalIgnoreCase) ? name["Hanci-Kurulum-".Length..] : "";
                if (f.EndsWith(".part", StringComparison.OrdinalIgnoreCase) || !AppVersion.IsNewer(version, CurrentVersion)) TryDelete(f);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Eski güncelleme dosyaları silinemedi.");
        }
    }

    // ── Kontrol ve indirme ────────────────────────────────────────

    public bool ShouldAutoCheck => _lastCheckAt is null || DateTimeOffset.Now - _lastCheckAt > TimeSpan.FromHours(24);

    /// <summary>Yönetici "Kontrol et" dedi: arka planda başlar, ekran durumu sorgulayarak izler.</summary>
    public void StartCheck()
    {
        if (Phase is UpdatePhaseDto.Checking or UpdatePhaseDto.Downloading or UpdatePhaseDto.Installing) return;
        _ = Task.Run(() => CheckAsync(CancellationToken.None));
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        var url = (await settings.GetAsync(SettingKeys.UpdateUrl, ct)).Trim();
        if (url.Length == 0)
        {
            _checkError = "Güncelleme adresi ayarlanmamış (Ayarlar > Güncelleme adresi). İnternet yoksa \"Dosyadan güncelle\" kullanılabilir.";
            return;
        }
        if (!await _gate.WaitAsync(0, ct)) return;
        try
        {
            Phase = UpdatePhaseDto.Checking;
            var baseUri = BaseUri(url);
            var manifestBytes = await ReadAsync(baseUri, UpdateFiles.Manifest, ct);
            var signature = System.Text.Encoding.ASCII.GetString(await ReadAsync(baseUri, UpdateFiles.Manifest + UpdateFiles.SignatureSuffix, ct));
            var manifest = Verify(manifestBytes, signature);
            _lastCheckAt = DateTimeOffset.Now;
            _checkError = null;

            if (!AppVersion.IsNewer(manifest.Version, CurrentVersion))
            {
                _available = null;
                _availableFile = null;
                Phase = UpdatePhaseDto.Idle;
                return;
            }

            _available = manifest;
            var target = Path.Combine(Packages, manifest.Setup);
            if (!(File.Exists(target) && UpdateSignature.Sha256Hex(target) == manifest.Sha256))
            {
                Phase = UpdatePhaseDto.Downloading;
                _percent = 0;
                await DownloadAsync(baseUri, manifest, target, ct);
            }
            _availableFile = target;
            Phase = UpdatePhaseDto.Ready;
            logger.LogInformation("Yeni sürüm hazır: {Version}", manifest.Version);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _checkError = ex switch
            {
                BusinessException b => b.Message,
                HttpRequestException h => $"Güncelleme sunucusuna ulaşılamadı ({(h.StatusCode is { } s ? (int)s : h.Message)}). İnternet bağlantısını kontrol edin.",
                TaskCanceledException => "Güncelleme sunucusu yanıt vermedi (zaman aşımı).",
                IOException io => $"Dosya okunamadı/yazılamadı: {io.Message}",
                _ => $"Güncelleme kontrol edilemedi: {ex.Message}",
            };
            Phase = _availableFile is not null && File.Exists(_availableFile) ? UpdatePhaseDto.Ready : UpdatePhaseDto.Idle;
            logger.LogWarning(ex, "Güncelleme kontrolü başarısız.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>İnternetsiz restoran: USB'den getirilen surum.json, imzası ve kurulum dosyası.</summary>
    public async Task ImportAsync(byte[] manifestBytes, string signature, Stream setup, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct)) throw new BusinessException("Şu anda başka bir güncelleme işlemi sürüyor.");
        try
        {
            if (Phase == UpdatePhaseDto.Installing) throw new BusinessException("Güncelleme zaten kuruluyor.");
            var manifest = Verify(manifestBytes, signature);
            if (!AppVersion.IsNewer(manifest.Version, CurrentVersion))
                throw new BusinessException($"Bu dosya ({manifest.Version}) kurulu sürümden ({CurrentVersion}) yeni değil.");

            Directory.CreateDirectory(Packages);
            var target = Path.Combine(Packages, manifest.Setup);
            var part = target + ".part";
            await using (var file = File.Create(part))
                await setup.CopyToAsync(file, ct);
            if (new FileInfo(part).Length != manifest.Size || UpdateSignature.Sha256Hex(part) != manifest.Sha256)
            {
                TryDelete(part);
                throw new BusinessException("Kurulum dosyası surum.json ile uyuşmuyor (bozuk veya değiştirilmiş). Dosyaları tekrar kopyalayın.");
            }
            File.Move(part, target, overwrite: true);
            _available = manifest;
            _availableFile = target;
            _checkError = null;
            Phase = UpdatePhaseDto.Ready;
            logger.LogInformation("Dosyadan güncelleme yüklendi: {Version}", manifest.Version);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ReleaseManifest Verify(byte[] manifestBytes, string signature)
    {
        if (!UpdateSignature.Verify(manifestBytes, signature))
            throw new BusinessException("Güncelleme imzası doğrulanamadı: dosyalar Hancı'dan gelmiyor veya değiştirilmiş. Güncelleme yapılmadı.");
        var m = JsonSerializer.Deserialize<ReleaseManifest>(manifestBytes, UpdateFiles.Json)
            ?? throw new BusinessException("surum.json okunamadı.");
        if (m.Setup != Path.GetFileName(m.Setup) || !m.Setup.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Version.TryParse(m.Version, out _))
            throw new BusinessException("surum.json geçersiz.");
        return m;
    }

    private async Task DownloadAsync(Uri baseUri, ReleaseManifest m, string target, CancellationToken ct)
    {
        Directory.CreateDirectory(Packages);
        var part = target + ".part";
        var source = new Uri(baseUri, m.Setup);
        await using (var output = File.Create(part))
        {
            await using var input = source.IsFile
                ? File.OpenRead(source.LocalPath)
                : await (await Http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, ct)).EnsureSuccessStatusCode().Content.ReadAsStreamAsync(ct);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
                if (total > m.Size) break;
                _percent = m.Size == 0 ? 0 : (int)(total * 100 / m.Size);
            }
        }
        if (new FileInfo(part).Length != m.Size || UpdateSignature.Sha256Hex(part) != m.Sha256)
        {
            TryDelete(part);
            throw new BusinessException("İndirilen kurulum dosyası bozuk (özet uyuşmuyor). Bir sonraki kontrolde tekrar indirilecek.");
        }
        File.Move(part, target, overwrite: true);
    }

    // ── Kurulum ───────────────────────────────────────────────────

    public async Task ApplyAsync(bool force, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct)) throw new BusinessException("Şu anda başka bir güncelleme işlemi sürüyor.");
        try
        {
            if (Phase != UpdatePhaseDto.Ready || _available is not { } m || _availableFile is not { } setup || !File.Exists(setup))
                throw new BusinessException("Kurulmaya hazır bir güncelleme yok.");
            if (!CanInstall)
                throw new BusinessException("Güncelleyici bulunamadı. Güncelleme sadece kurulum programıyla kurulmuş Ana PC'de yapılabilir.");

            int open;
            await using (var scope = scopes.CreateAsyncScope())
                open = await scope.ServiceProvider.GetRequiredService<HanciDbContext>().Checks.CountAsync(c => c.Status == CheckStatus.Open, ct);
            if (open > 0 && !force)
                throw new BusinessException($"{open} açık hesap var. Güncelleme birkaç dakika sürer ve bu sırada sipariş alınamaz.");

            if (UpdateSignature.Sha256Hex(setup) != m.Sha256)
            {
                TryDelete(setup);
                _availableFile = null;
                Phase = UpdatePhaseDto.Idle;
                throw new BusinessException("Kurulum dosyası bozulmuş; tekrar indirilmesi gerekiyor (Kontrol et).");
            }

            Phase = UpdatePhaseDto.Installing; // bundan sonra yazma istekleri reddedilir
            try
            {
                var backupResult = await backup.RunAsync(ct, sendOffsite: false);

                var runDir = Path.Combine(Folder, "calisan");
                Directory.CreateDirectory(runDir);
                var updater = Path.Combine(runDir, UpdateFiles.UpdaterExe);
                File.Copy(UpdaterPath, updater, overwrite: true);

                var csb = new NpgsqlConnectionStringBuilder(config.GetConnectionString("Hanci"));
                var port = config.GetValue("Hanci:Port", ApiConstants.DefaultPort);
                var previous = Path.Combine(Setups, $"Hanci-Kurulum-{CurrentVersion}.exe");
                var request = new ServerUpdateRequest(
                    setup, File.Exists(previous) ? previous : null, CurrentVersion, m.Version,
                    backupResult.File, config["Hanci:PgBinFolder"] ?? "", csb.Database!, csb.Username!,
                    $"http://localhost:{port}/api/info", ServerSetup.ServerService, ResultFile, Path.Combine(Folder, "guncelleme.log"));
                var requestFile = Path.Combine(runDir, "istek.json");
                await File.WriteAllBytesAsync(requestFile, JsonSerializer.SerializeToUtf8Bytes(request, UpdateFiles.Json), ct);
                TryDelete(ResultFile);

                var psi = new ProcessStartInfo(updater) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = runDir };
                psi.ArgumentList.Add("sunucu");
                psi.ArgumentList.Add(requestFile);
                // Geri alma gerekirse psql/pg_restore bu bilgilerle bağlanır (şifre komut satırında görünmez)
                psi.Environment["PGHOST"] = csb.Host ?? "localhost";
                psi.Environment["PGPORT"] = csb.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                psi.Environment["PGUSER"] = csb.Username ?? "";
                psi.Environment["PGPASSWORD"] = csb.Password ?? "";
                Process.Start(psi)?.Dispose();

                await using (var scope = scopes.CreateAsyncScope())
                {
                    scope.ServiceProvider.GetRequiredService<AuditService>()
                        .Log("Update.Started", "Update", null, new { From = CurrentVersion, To = m.Version, OpenChecks = open, Backup = backupResult.File });
                    await scope.ServiceProvider.GetRequiredService<HanciDbContext>().SaveChangesAsync(CancellationToken.None);
                }
                logger.LogWarning("Güncelleme başlatıldı: {From} → {To}", CurrentVersion, m.Version);
                await notifier.ServerUpdatingAsync(m.Version);
            }
            catch
            {
                Phase = UpdatePhaseDto.Ready;
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Schedule(bool dayEnd)
    {
        Directory.CreateDirectory(Folder);
        if (dayEnd) File.WriteAllText(ScheduleFile, DateTimeOffset.Now.ToString("O"));
        else TryDelete(ScheduleFile);
    }

    /// <summary>Gün sonu alındı (açık hesap ve açık kasa yok): planlanmış güncelleme varsa birazdan kurulur.</summary>
    public void OnDayClosed()
    {
        if (!File.Exists(ScheduleFile) || Phase != UpdatePhaseDto.Ready) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30)); // Z raporu yazdırılsın, ekranlar güncellensin
            try { await ApplyAsync(force: false, CancellationToken.None); }
            catch (Exception ex)
            {
                _checkError = $"Gün sonu güncellemesi başlatılamadı: {ex.Message}";
                logger.LogError(ex, "Gün sonu güncellemesi başlatılamadı.");
            }
        });
    }

    // ── Yardımcılar ───────────────────────────────────────────────

    /// <summary>Adres: https://.../ veya bir klasör (USB, ağ paylaşımı).</summary>
    private static Uri BaseUri(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            return new Uri(url.EndsWith('/') ? url : url + "/");
        var folder = Path.GetFullPath(url);
        return new Uri(folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar);
    }

    private static async Task<byte[]> ReadAsync(Uri baseUri, string name, CancellationToken ct)
    {
        var uri = new Uri(baseUri, name);
        if (uri.IsFile) return await File.ReadAllBytesAsync(uri.LocalPath, ct);
        using var response = await Http.GetAsync(uri, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Hanci-Guncelleme/1.0");
        return http;
    }

    private void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Silinemedi: {File}", file); }
    }

    /// <summary>Güncelleyici'ye verilen istek. Alan adları Hanci.Guncelleyici'deki kayıtla aynı olmalı.</summary>
    private sealed record ServerUpdateRequest(
        string SetupPath, string? PreviousSetupPath, string FromVersion, string ToVersion,
        string BackupFile, string PgBin, string DbName, string DbOwner,
        string HealthUrl, string ServiceName, string ResultFile, string LogFile);

    /// <summary>Güncelleyici'nin yazdığı sonuç.</summary>
    private sealed record UpdateResult(bool Ok, string From, string To, string Message, DateTimeOffset At);
}

/// <summary>Güncellemenin sonucunu işler; günde bir yeni sürüm kontrolü yapar (açılıştan 2 dk sonra ilk kontrol).</summary>
public sealed class UpdateWorker(UpdateService updates, RestoreService restores) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var firstCheck = DateTime.UtcNow.AddMinutes(2); // açılışı yavaşlatmasın
        while (!stoppingToken.IsCancellationRequested)
        {
            await updates.ProcessResultAsync(stoppingToken);
            await restores.ProcessResultAsync(stoppingToken);
            if (DateTime.UtcNow >= firstCheck && updates.ShouldAutoCheck && updates.Phase is UpdatePhaseDto.Idle or UpdatePhaseDto.Ready)
                await updates.CheckAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }
}
