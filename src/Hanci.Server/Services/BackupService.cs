using System.Diagnostics;
using System.Globalization;
using Hanci.Contracts;
using Hanci.Server.Infrastructure;
using Npgsql;

namespace Hanci.Server.Services;

public sealed record BackupResult(string File, long SizeBytes, DateTimeOffset At);

/// <summary>
/// pg_dump ile sıkıştırılmış yedek (.backup) alır ve eski yedekleri temizler.
/// Geri yükleme kurulum/bakım aracından yapılır (çalışan sistemin üstüne yazmamak için).
/// </summary>
public sealed class BackupService(IConfiguration config, SettingsService settings, ILogger<BackupService> logger)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    public BackupResult? LastBackup { get; private set; }
    public string? LastError { get; private set; }

    public async Task<BackupResult> RunAsync(CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) throw new BusinessException("Şu anda zaten bir yedekleme sürüyor.");
        try
        {
            var folder = await settings.GetAsync(SettingKeys.BackupFolder, ct);
            if (!SettingsService.IsLocalFolder(folder))
                throw new BusinessException($"Yedek klasörü bu bilgisayarda bir klasör olmalı ({folder}). Yönetim > Ayarlar'dan düzeltin.");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"hanci-{DateTime.Now:yyyyMMdd-HHmmss}.backup");
            var csb = new NpgsqlConnectionStringBuilder(config.GetConnectionString("Hanci"));

            var psi = new ProcessStartInfo(await FindPgDumpAsync(ct))
            {
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in new[] { "-h", csb.Host!, "-p", csb.Port.ToString(CultureInfo.InvariantCulture), "-U", csb.Username!, "-d", csb.Database!, "-F", "c", "-f", file })
                psi.ArgumentList.Add(arg);
            psi.Environment["PGPASSWORD"] = csb.Password ?? ""; // şifre komut satırında görünmesin

            using var process = Process.Start(psi) ?? throw new BusinessException("pg_dump başlatılamadı.");
            var stderr = await process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0)
            {
                TryDelete(file);
                throw new BusinessException($"Yedekleme başarısız: {stderr.Trim()}");
            }

            await CleanupAsync(folder, ct);
            LastBackup = new BackupResult(file, new FileInfo(file).Length, DateTimeOffset.Now);
            LastError = null;
            logger.LogInformation("Yedek alındı: {File}", file);
            await CopyAsync(file, ct);
            return LastBackup;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LastError = ex.Message;
            logger.LogError(ex, "Yedekleme başarısız.");
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<string> FindPgDumpAsync(CancellationToken ct)
    {
        // Önce kurulumla gelen pg_dump; ayardaki yol ancak bu bilgisayardaki bir pg_dump.exe ise kullanılır (SYSTEM yetkisiyle çalışır)
        var configured = await settings.GetAsync(SettingKeys.PgDumpPath, ct);
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "..", "pgsql", "bin", "pg_dump.exe"),
            Path.Combine(AppContext.BaseDirectory, "pgsql", "bin", "pg_dump.exe"),
            config["Hanci:PgBinFolder"] is { Length: > 0 } bin ? Path.Combine(bin, "pg_dump.exe") : "",
            SettingsService.IsSafePgDump(configured) ? configured.Trim() : "",
        ];
        return candidates.FirstOrDefault(c => c.Length > 0 && File.Exists(c))
            ?? throw new BusinessException("pg_dump.exe bulunamadı. Ayarlar > Yedekleme > pg_dump yolu girilmeli.");
    }

    public string? CopyError { get; private set; }
    public DateTimeOffset? LastCopyAt { get; private set; }

    /// <summary>
    /// İkinci kopya (USB bellek, başka disk): bilgisayarın diski bozulursa yedek de gitmesin. Ağ klasörü kabul edilmez (1.4):
    /// yedekte tüm veriler var; SYSTEM yetkisiyle başka bilgisayara yazılmasın.
    /// Kopyalanamazsa (USB takılı değil) yedek yine geçerlidir; hata ekranda gösterilir.
    /// </summary>
    private async Task CopyAsync(string file, CancellationToken ct)
    {
        var target = (await settings.GetAsync(SettingKeys.BackupCopyFolder, ct)).Trim();
        if (target.Length == 0) { CopyError = null; return; }
        if (!SettingsService.IsLocalFolder(target))
        {
            CopyError = $"İkinci kopya alınmadı: {target} bu bilgisayarda bir klasör değil. Ağ klasörü yerine USB bellek veya ikinci disk seçin.";
            return;
        }
        try
        {
            Directory.CreateDirectory(target);
            var dest = Path.Combine(target, Path.GetFileName(file));
            var temp = dest + ".kopyalaniyor";
            await using (var src = File.OpenRead(file))
            await using (var dst = File.Create(temp))
                await src.CopyToAsync(dst, ct);
            File.Move(temp, dest, overwrite: true);
            await CleanupAsync(target, ct);
            CopyError = null;
            LastCopyAt = DateTimeOffset.Now;
            logger.LogInformation("Yedeğin kopyası: {File}", dest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            CopyError = $"İkinci kopya alınamadı ({target}): {ex.Message}";
            logger.LogWarning(ex, "Yedeğin ikinci kopyası alınamadı: {Target}", target);
        }
    }

    /// <summary>Klasördeki yedekler (en yeni önce). Program yeniden başlasa da son yedek buradan görünür.</summary>
    public async Task<BackupStatusDto> GetStatusAsync(CancellationToken ct)
    {
        var folder = await settings.GetAsync(SettingKeys.BackupFolder, ct);
        var copy = (await settings.GetAsync(SettingKeys.BackupCopyFolder, ct)).Trim();
        List<BackupFileDto> files = [];
        try
        {
            if (Directory.Exists(folder))
                files = Directory.EnumerateFiles(folder, "hanci-*.backup").Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(10)
                    .Select(f => new BackupFileDto(f.Name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc))).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Yedek klasörü okunamadı."); }
        return new BackupStatusDto(folder, copy.Length == 0 ? null : copy, files.FirstOrDefault(), LastError, CopyError, LastCopyAt, files);
    }

    private async Task CleanupAsync(string folder, CancellationToken ct)
    {
        var keepDays = (int)await settings.GetDecimalAsync(SettingKeys.BackupKeepDays, ct);
        if (keepDays <= 0) return;
        var limit = DateTime.Now.AddDays(-keepDays);
        foreach (var old in Directory.EnumerateFiles(folder, "hanci-*.backup").Select(f => new FileInfo(f)).Where(f => f.CreationTime < limit))
            TryDelete(old.FullName);
    }

    private void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException ex) { logger.LogWarning(ex, "Silinemedi: {File}", file); }
    }
}

/// <summary>Her gün ayarlanan saatte otomatik yedek. Bilgisayar o saatte kapalıysa açıldığında o günün yedeğini alır.</summary>
public sealed class BackupWorker(BackupService backup, SettingsService settings, ILogger<BackupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateOnly? lastRun = null;
        try
        {
            // Program gün içinde yeniden başladıysa ve bugünün yedeği zaten varsa tekrar alınmaz.
            if ((await backup.GetStatusAsync(stoppingToken)).Last is { } last && DateOnly.FromDateTime(last.At.LocalDateTime) == DateOnly.FromDateTime(DateTime.Now))
                lastRun = DateOnly.FromDateTime(DateTime.Now);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning(ex, "Yedek durumu okunamadı."); }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var time = TimeOnly.TryParseExact(await settings.GetAsync(SettingKeys.BackupTime, stoppingToken), "HH:mm", out var t) ? t : new TimeOnly(4, 0);
                var now = DateTime.Now;
                var today = DateOnly.FromDateTime(now);
                if (lastRun != today && TimeOnly.FromDateTime(now) >= time)
                {
                    lastRun = today;
                    await backup.RunAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Otomatik yedekleme başarısız.");
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
