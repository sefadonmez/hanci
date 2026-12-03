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
        var configured = await settings.GetAsync(SettingKeys.PgDumpPath, ct);
        string[] candidates =
        [
            configured,
            config["Hanci:PgBinFolder"] is { Length: > 0 } bin ? Path.Combine(bin, "pg_dump.exe") : "",
            Path.Combine(AppContext.BaseDirectory, "pgsql", "bin", "pg_dump.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "pgsql", "bin", "pg_dump.exe"),
        ];
        return candidates.FirstOrDefault(c => c.Length > 0 && File.Exists(c))
            ?? throw new BusinessException("pg_dump.exe bulunamadı. Ayarlar > Yedekleme > pg_dump yolu girilmeli.");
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
