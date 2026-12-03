using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using Hanci.Contracts;

namespace Hanci.Desktop.Services;

/// <summary>
/// Bu bilgisayardaki programı Ana PC'deki sürüme getirir. İnternet ve yönetici yetkisi gerekmez:
/// paket Ana PC'den gelir, imzası ve özeti doğrulanır; dosyaları program kapandıktan sonra Güncelleyici değiştirir.
/// </summary>
public static class ClientUpdater
{
    public static string CurrentVersion { get; } = AppVersion.Of(typeof(ClientUpdater).Assembly);

    private static string Work => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hanci", "guncelleme");
    private static string ProgramDir => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

    public static bool NeedsUpdate(string serverVersion) => serverVersion != CurrentVersion;

    /// <summary>Kurulum programıyla kurulmuş mu? (Geliştirme ortamında güncelleyici yoktur.)</summary>
    public static bool CanSelfUpdate => File.Exists(Path.Combine(ProgramDir, UpdateFiles.UpdaterExe));

    public static async Task UpdateAsync(ApiClient api, string version, IProgress<int> progress)
    {
        EnsureWritable();
        Directory.CreateDirectory(Work);

        var manifestBytes = await api.GetBytesAsync($"/api/update/client/{UpdateFiles.ClientManifest}");
        var signature = Encoding.ASCII.GetString(await api.GetBytesAsync($"/api/update/client/{UpdateFiles.ClientManifest}{UpdateFiles.SignatureSuffix}"));
        if (!UpdateSignature.Verify(manifestBytes, signature))
            throw new InvalidDataException("Güncelleme paketinin imzası doğrulanamadı; paket Hancı'dan gelmiyor olabilir. Güncelleme yapılmadı.");
        var manifest = JsonSerializer.Deserialize<ClientPackageManifest>(manifestBytes, UpdateFiles.Json)
            ?? throw new InvalidDataException("Paket bilgisi okunamadı.");
        if (manifest.Version != version)
            throw new InvalidDataException($"Ana PC'deki paket ({manifest.Version}) Ana PC sürümüyle ({version}) uyuşmuyor. Ana PC'yi yeniden başlatıp tekrar deneyin.");

        var zip = Path.Combine(Work, UpdateFiles.ClientPackage);
        await api.DownloadAsync($"/api/update/client/{UpdateFiles.ClientPackage}", zip, manifest.Size, progress);
        if (new FileInfo(zip).Length != manifest.Size || UpdateSignature.Sha256Hex(zip) != manifest.Sha256)
            throw new InvalidDataException("İndirilen paket bozuk (özet uyuşmuyor). Tekrar deneyin.");

        var newDir = Path.Combine(Work, "yeni");
        if (Directory.Exists(newDir)) Directory.Delete(newDir, true);
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, newDir));
        File.Delete(zip);
        if (!File.Exists(Path.Combine(newDir, "Hanci.Desktop.exe")))
            throw new InvalidDataException("Paket eksik: Hanci.Desktop.exe yok.");

        // Güncelleyici kendi kopyasından çalışır (program klasöründeki dosyaların üstüne yazabilmesi için)
        var updater = Path.Combine(Work, UpdateFiles.UpdaterExe);
        var source = Path.Combine(newDir, UpdateFiles.UpdaterExe);
        File.Copy(File.Exists(source) ? source : Path.Combine(ProgramDir, UpdateFiles.UpdaterExe), updater, overwrite: true);

        var request = new ClientUpdateRequest(Environment.ProcessId, newDir, ProgramDir,
            Path.Combine(ProgramDir, "Hanci.Desktop.exe"), Path.Combine(Work, "eski"), Path.Combine(Work, "guncelleme.log"));
        var requestFile = Path.Combine(Work, "istek.json");
        await File.WriteAllBytesAsync(requestFile, JsonSerializer.SerializeToUtf8Bytes(request, UpdateFiles.Json));

        var psi = new ProcessStartInfo(updater) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Work };
        psi.ArgumentList.Add("istemci");
        psi.ArgumentList.Add(requestFile);
        Process.Start(psi)?.Dispose();
        Application.Current.Shutdown();
    }

    /// <summary>Kurulum, program klasörüne kullanıcıların yazma izni verir. Yoksa (elle kopyalanmışsa) baştan söyle.</summary>
    private static void EnsureWritable()
    {
        var probe = Path.Combine(ProgramDir, $".yazma-testi-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new UnauthorizedAccessException(
                "Program klasörüne yazılamıyor. Bu bilgisayarda Hancı kurulum dosyasını bir kez \"Garson PC\" seçeneğiyle çalıştırın; sonraki güncellemeler otomatik olur.");
        }
    }

    /// <summary>Alan adları Hanci.Guncelleyici'deki kayıtla aynı olmalı.</summary>
    private sealed record ClientUpdateRequest(int Pid, string SourceDir, string TargetDir, string Exe, string BackupDir, string LogFile);
}
