using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Hanci.Contracts;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hanci.Server.Services;

/// <summary>
/// Yedekten geri yükleme (fidye yazılımı, disk arızası, yeni bilgisayar). Sadece Ana PC'nin başından yapılır.
/// 1) Dosya Ana PC'deki çalışma klasörüne alınır (şifreliyse parolayla açılır; USB çıkarılsa da işlem yarıda kalmaz).
/// 2) Hancı yedeği mi ve bu sürümle uyumlu mu bakılır (yedekteki veritabanı sürümleri bu programda olmalı).
/// 3) Şu anki verinin güvenlik yedeği alınır.
/// 4) Güncelleyici sunucuyu durdurur, veritabanını yedekteki hâline getirir, sunucuyu açar.
///    Geri yükleme başarısız olursa güvenlik yedeğine döner: veri kaybolmaz.
/// </summary>
public sealed class RestoreService(
    IConfiguration config, ServerPaths paths, BackupService backup, SettingsService settings, OffsiteBackupService offsite,
    UpdateService updates, Notifier notifier, IServiceScopeFactory scopes, ILogger<RestoreService> logger)
{
    private int _running;
    private RestoreResult? _last;
    public bool IsRestoring => Volatile.Read(ref _running) == 1;

    private string Folder => Path.Combine(paths.DataFolder, "GeriYukleme");
    private string Prepared => Path.Combine(Folder, "geri-yukle.backup");
    private string ResultFile => Path.Combine(Folder, "sonuc.json");
    private string LastResultFile => Path.Combine(Folder, "son-sonuc.json");

    public static bool IsMainPc(HttpContext ctx) => ctx.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);

    public static void RequireMainPc(HttpContext ctx)
    {
        if (!IsMainPc(ctx))
            throw new BusinessException("Bu işlem sadece Ana PC'nin başından yapılabilir (yedeğin başka yere gönderilmesi ve geri yüklenmesi için yönetici PIN'i yetmez).",
                StatusCodes.Status403Forbidden);
    }

    // ---------- Durum ve dosyalar ----------

    public async Task<RestoreStatusDto> GetStatusAsync(bool isMainPc, CancellationToken ct)
    {
        await ProcessResultAsync(ct);
        var list = isMainPc ? await CandidatesAsync(ct) : [];
        return new RestoreStatusDto(isMainPc, isMainPc && UpdateService.CanInstall, IsRestoring, _last?.Message, _last?.Ok ?? false, _last?.At, list);
    }

    private async Task<List<RestoreCandidateDto>> CandidatesAsync(CancellationToken ct)
    {
        var sources = new List<(string Folder, string Name)>
        {
            (await settings.GetAsync(SettingKeys.BackupFolder, ct), "Ana PC"),
            ((await settings.GetAsync(SettingKeys.BackupCopyFolder, ct)).Trim(), OffsiteBackupService.UsbTarget),
            ((await offsite.GetSettingsAsync(true, ct)).CloudFolder, OffsiteBackupService.CloudTarget),
        };
        var list = new List<RestoreCandidateDto>();
        foreach (var (folder, name) in sources.Where(s => s.Folder.Length > 0).DistinctBy(s => s.Folder.ToUpperInvariant()))
        {
            try
            {
                if (!SettingsService.IsLocalFolder(folder) || !Directory.Exists(folder)) continue;
                foreach (var f in Directory.EnumerateFiles(folder, "hanci-*.*").Select(f => new FileInfo(f))
                             .Where(f => f.Extension is ".backup" or BackupCrypto.Extension))
                    list.Add(new RestoreCandidateDto(f.FullName, name, f.Length, new DateTimeOffset(f.LastWriteTimeUtc), f.Extension == BackupCrypto.Extension));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Yedek klasörü okunamadı: {Folder}", folder); }
        }
        return list.OrderByDescending(c => c.At).Take(40).ToList();
    }

    // ---------- Geri yükleme ----------

    public async Task<string> StartAsync(RestoreRequest r, CancellationToken ct)
    {
        if (r.Confirm.Trim() != RestoreRequest.ConfirmText)
            throw new BusinessException($"Onay için \"{RestoreRequest.ConfirmText}\" yazın.");
        if (!UpdateService.CanInstall)
            throw new BusinessException("Geri yükleme sadece kurulum programıyla kurulmuş Ana PC'de yapılabilir.");
        if (updates.IsInstalling) throw new BusinessException("Şu anda güncelleme kuruluyor; bitince tekrar deneyin.");
        var path = r.Path.Trim();
        if (!SettingsService.IsLocalFolder(path) || Path.GetExtension(path) is not (".backup" or BackupCrypto.Extension) || !File.Exists(path))
            throw new BusinessException("Yedek dosyası bulunamadı. Bu bilgisayardaki bir .backup veya .hyedek dosyası seçin.");
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) throw new BusinessException("Şu anda zaten bir geri yükleme sürüyor.");

        var launched = false;
        try
        {
            Directory.CreateDirectory(Folder);
            TryDelete(Prepared);
            TryDelete(ResultFile);
            var encrypted = BackupCrypto.IsEncrypted(path);
            if (encrypted)
            {
                if (string.IsNullOrEmpty(r.Password)) throw new BusinessException("Bu yedek şifreli: yedek parolasını girin.");
                try
                {
                    await using var src = File.OpenRead(path);
                    await using var dst = File.Create(Prepared);
                    await BackupCrypto.DecryptAsync(src, dst, r.Password, ct);
                }
                catch (BackupDecryptException ex) { throw new BusinessException(ex.Message); }
            }
            else File.Copy(path, Prepared, overwrite: true);

            await VerifyAsync(Prepared, ct);

            // Şu anki veri: geri yükleme başarısız olursa buna dönülür (yönetici sonra fikir değiştirirse de elde olsun)
            var safety = await backup.RunAsync(ct, sendOffsite: false);

            var runDir = Path.Combine(Folder, "calisan");
            Directory.CreateDirectory(runDir);
            var updater = Path.Combine(runDir, UpdateFiles.UpdaterExe);
            File.Copy(Path.Combine(AppContext.BaseDirectory, UpdateFiles.UpdaterExe), updater, overwrite: true);
            var csb = new NpgsqlConnectionStringBuilder(config.GetConnectionString("Hanci"));
            var port = config.GetValue("Hanci:Port", ApiConstants.DefaultPort);
            var request = new RestoreRequestFile(Prepared, safety.File, PgBin(), csb.Database!, csb.Username!,
                $"http://localhost:{port}/api/info", updates.CurrentVersion, ServerSetup.ServerService, ResultFile, Path.Combine(Folder, "geri-yukleme.log"));
            var requestFile = Path.Combine(runDir, "istek.json");
            await File.WriteAllBytesAsync(requestFile, JsonSerializer.SerializeToUtf8Bytes(request, UpdateFiles.Json), ct);

            await using (var scope = scopes.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<AuditService>().Log("Backup.RestoreStarted", "Backup", null,
                    new { File = Path.GetFileName(path), Encrypted = encrypted, Safety = Path.GetFileName(safety.File) });
                await scope.ServiceProvider.GetRequiredService<HanciDbContext>().SaveChangesAsync(CancellationToken.None);
            }

            var psi = new ProcessStartInfo(updater) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = runDir };
            psi.ArgumentList.Add("geri-yukle");
            psi.ArgumentList.Add(requestFile);
            psi.Environment["PGHOST"] = csb.Host ?? "localhost";
            psi.Environment["PGPORT"] = csb.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            psi.Environment["PGUSER"] = csb.Username ?? "";
            psi.Environment["PGPASSWORD"] = csb.Password ?? ""; // komut satırında görünmesin
            Process.Start(psi)?.Dispose();
            launched = true;
            logger.LogWarning("Yedekten geri yükleme başlatıldı: {File}", Path.GetFileName(path));
            await notifier.ServerRestoringAsync(Path.GetFileName(path));
            return $"Geri yükleme başladı ({Path.GetFileName(path)}). Hancı birkaç dakika kapalı kalacak; tüm cihazlar bekleme ekranına geçer.";
        }
        finally
        {
            if (!launched)
            {
                TryDelete(Prepared); // açılmış (şifresiz) kopya ortada kalmasın
                Volatile.Write(ref _running, 0);
            }
        }
    }

    /// <summary>pg_restore ile dosyayı okur: Hancı yedeği mi, bu sürümün tanımadığı bir veritabanı sürümü var mı?</summary>
    private async Task VerifyAsync(string file, CancellationToken ct)
    {
        var restore = Path.Combine(PgBin(), "pg_restore.exe");
        if (!File.Exists(restore)) throw new BusinessException("pg_restore.exe bulunamadı (PostgreSQL klasörü).");
        var (code, output) = await RunAsync(restore, ["--data-only", "--table=__ef_migrations", "--file=-", file], ct);
        if (code != 0) throw new BusinessException("Bu dosya okunamadı: Hancı yedeği değil ya da bozuk.");
        var inBackup = ParseMigrations(output);
        if (inBackup.Count == 0) throw new BusinessException("Bu dosya Hancı yedeği değil.");
        HashSet<string> known;
        await using (var scope = scopes.CreateAsyncScope())
            known = scope.ServiceProvider.GetRequiredService<HanciDbContext>().Database.GetMigrations().ToHashSet();
        if (inBackup.Any(m => !known.Contains(m)))
            throw new BusinessException("Bu yedek daha yeni bir Hancı sürümünden alınmış. Önce Hancı'yı güncelleyin, sonra geri yükleyin.");
    }

    /// <summary>pg_restore çıktısındaki "COPY ... __ef_migrations ... FROM stdin;" bloğundan migration adları.</summary>
    public static List<string> ParseMigrations(string sql)
    {
        var list = new List<string>();
        var inCopy = false;
        foreach (var raw in sql.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!inCopy) { inCopy = line.StartsWith("COPY ", StringComparison.Ordinal) && line.Contains("__ef_migrations") && line.EndsWith("FROM stdin;"); continue; }
            if (line == "\\.") break;
            var id = line.Split('\t')[0];
            if (id.Length > 0) list.Add(id);
        }
        return list;
    }

    private string PgBin()
    {
        string[] candidates =
        [
            config["Hanci:PgBinFolder"] ?? "",
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "pgsql", "bin")),
            Path.Combine(AppContext.BaseDirectory, "pgsql", "bin"),
        ];
        return candidates.FirstOrDefault(c => c.Length > 0 && File.Exists(Path.Combine(c, "pg_restore.exe"))) ?? candidates[0];
    }

    private static async Task<(int Code, string Output)> RunAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LANGUAGE"] = "en";
        using var p = Process.Start(psi) ?? throw new BusinessException($"{Path.GetFileName(exe)} başlatılamadı.");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try { await p.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } throw new BusinessException("Yedek dosyası okunurken zaman aşımı."); }
        await stderr;
        return (p.ExitCode, await stdout);
    }

    // ---------- Sonuç ----------

    /// <summary>Güncelleyici, sunucu yeniden açıldıktan sonra sonucu yazar; burada işlem kaydına geçer ve açılmış kopya silinir.</summary>
    public async Task ProcessResultAsync(CancellationToken ct)
    {
        try
        {
            if (_last is null && File.Exists(LastResultFile))
                _last = JsonSerializer.Deserialize<RestoreResult>(await File.ReadAllBytesAsync(LastResultFile, ct), UpdateFiles.Json);
            if (!File.Exists(ResultFile)) return;
            var result = JsonSerializer.Deserialize<RestoreResult>(await File.ReadAllBytesAsync(ResultFile, ct), UpdateFiles.Json);
            File.Move(ResultFile, LastResultFile, overwrite: true);
            TryDelete(Prepared);
            if (result is null) return;
            _last = result;
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<AuditService>()
                .Log(result.Ok ? "Backup.Restored" : "Backup.RestoreFailed", "Backup", null, new { result.Message });
            await scope.ServiceProvider.GetRequiredService<HanciDbContext>().SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Geri yükleme sonucu okunamadı.");
        }
    }

    private void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Silinemedi: {File}", file); }
    }

    /// <summary>Güncelleyici'ye verilen istek. Alan adları Hanci.Guncelleyici'deki kayıtla aynı olmalı.</summary>
    private sealed record RestoreRequestFile(string BackupFile, string SafetyBackupFile, string PgBin, string DbName, string DbOwner,
        string HealthUrl, string Version, string ServiceName, string ResultFile, string LogFile);

    private sealed record RestoreResult(bool Ok, string Message, DateTimeOffset At);
}
