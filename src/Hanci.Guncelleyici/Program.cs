using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hanci.Guncelleyici;

// Hancı Güncelleyici. Komutlar:
//   sunucu <istek.json>        Ana PC güncellemesi (Hancı sunucusu başlatır)
//   istemci <istek.json>       Bu bilgisayardaki programı yenile (Hancı programı başlatır)
//   geri-yukle <istek.json>    Veritabanını yedekten geri yükle (Hancı sunucusu başlatır)
//   anahtar-uret <ozel.pem> <acik.pem>
//   imzala <ozel.pem> <dosya>                                  → <dosya>.sig
//   istemci-paketi <program-klasoru> <cikti> <surum> <ozel.pem> → program.zip, program.json(.sig)
//   surum <kurulum.exe> <surum> <notlar.txt> <ozel.pem>        → kurulumun yanına surum.json(.sig)
try
{
    return args switch
    {
        ["sunucu", var request] => await ServerUpdate.RunAsync(Load<ServerUpdateRequest>(request, Json.Default.ServerUpdateRequest)),
        ["istemci", var request] => await ClientUpdate.RunAsync(Load<ClientUpdateRequest>(request, Json.Default.ClientUpdateRequest)),
        ["geri-yukle", var request] => await Restore.RunAsync(Load<RestoreRequest>(request, Json.Default.RestoreRequest)),
        ["anahtar-uret", var priv, var pub] => Signing.GenerateKeys(priv, pub),
        ["imzala", var priv, var file] => Signing.SignFile(priv, file),
        ["istemci-paketi", var dir, var output, var version, var priv] => Packaging.ClientPackage(dir, output, version, priv),
        ["surum", var setup, var version, var notes, var priv] => Packaging.Release(setup, version, notes, priv),
        _ => Usage(),
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"HATA: {ex.Message}");
    return 1;
}

static T Load<T>(string file, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
    JsonSerializer.Deserialize(File.ReadAllBytes(file), type) ?? throw new InvalidDataException("İstek dosyası boş.");

static int Usage()
{
    Console.Error.WriteLine("Hancı Güncelleyici — bu program Hancı tarafından çalıştırılır.");
    return 2;
}

namespace Hanci.Guncelleyici
{
    public sealed record ServerUpdateRequest(
        string SetupPath, string? PreviousSetupPath, string FromVersion, string ToVersion,
        string BackupFile, string PgBin, string DbName, string DbOwner,
        string HealthUrl, string ServiceName, string ResultFile, string LogFile);

    public sealed record ClientUpdateRequest(int Pid, string SourceDir, string TargetDir, string Exe, string BackupDir, string LogFile);

    public sealed record UpdateResult(bool Ok, string From, string To, string Message, DateTimeOffset At);

    public sealed record RestoreRequest(string BackupFile, string SafetyBackupFile, string PgBin, string DbName, string DbOwner,
        string HealthUrl, string Version, string ServiceName, string ResultFile, string LogFile);
    public sealed record RestoreResult(bool Ok, string Message, DateTimeOffset At);

    public sealed record ReleaseManifest(string Version, DateTimeOffset Date, string Notes, string Setup, string Sha256, long Size);
    public sealed record ClientPackageManifest(string Version, string File, string Sha256, long Size);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
    [JsonSerializable(typeof(ServerUpdateRequest))]
    [JsonSerializable(typeof(ClientUpdateRequest))]
    [JsonSerializable(typeof(UpdateResult))]
    [JsonSerializable(typeof(RestoreRequest))]
    [JsonSerializable(typeof(RestoreResult))]
    [JsonSerializable(typeof(ReleaseManifest))]
    [JsonSerializable(typeof(ClientPackageManifest))]
    internal sealed partial class Json : JsonSerializerContext;

    internal sealed class Log(string file)
    {
        public void Write(string message)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
            Console.WriteLine(line);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
        }
    }

    internal static class Proc
    {
        /// <summary>Programı çalıştırır, bitmesini bekler. Çıktı günlüğe yazılır.</summary>
        public static int Run(Log log, string exe, IEnumerable<string> args, TimeSpan timeout, IDictionary<string, string>? env = null)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            // PostgreSQL araçlarının mesajları İngilizce ve UTF-8 olsun (günlükte bozuk karakter çıkmasın)
            psi.Environment["LANGUAGE"] = "en";
            psi.Environment["PGCLIENTENCODING"] = "UTF8";
            if (env is not null) foreach (var (k, v) in env) psi.Environment[k] = v;

            log.Write($"> {Path.GetFileName(exe)} {string.Join(' ', psi.ArgumentList)}");
            using var p = Process.Start(psi) ?? throw new InvalidOperationException($"{exe} başlatılamadı.");
            var output = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) lock (output) output.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeout))
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                log.Write($"  zaman aşımı ({timeout.TotalMinutes:0} dk)");
                return -1;
            }
            p.WaitForExit();
            if (output.Length > 0) log.Write("  " + output.ToString().Trim().Replace("\n", "\n  "));
            log.Write($"  çıkış kodu: {p.ExitCode}");
            return p.ExitCode;
        }
    }

    /// <summary>
    /// Ana PC güncellemesi. Sunucu yedeği almış ve imzayı doğrulamış olarak bizi çağırır.
    /// 1) Sunucuyu durdur 2) Yeni kurulumu sessiz çalıştır 3) Sunucu yeni sürümle açıldı mı?
    /// Açılmadıysa: veritabanını güncelleme öncesi yedekten geri yükle, eski sürümü kur.
    /// </summary>
    internal static class ServerUpdate
    {
        public static async Task<int> RunAsync(ServerUpdateRequest r)
        {
            var log = new Log(r.LogFile);
            log.Write($"=== Güncelleme başlıyor: {r.FromVersion} → {r.ToVersion} ===");
            await Task.Delay(TimeSpan.FromSeconds(3)); // sunucu, isteği yanıtlayabilsin

            string message;
            var ok = false;
            try
            {
                StopService(log, r.ServiceName);
                var code = RunSetup(log, r.SetupPath);
                if (code == 0 && await WaitHealthyAsync(log, r.HealthUrl, r.ToVersion, TimeSpan.FromMinutes(4)))
                {
                    ok = true;
                    message = $"Hancı {r.ToVersion} sürümüne güncellendi.";
                }
                else
                {
                    message = code == 0
                        ? $"Yeni sürüm ({r.ToVersion}) çalışmadı."
                        : $"Kurulum tamamlanamadı (kod {code}).";
                    log.Write(message + " Eski sürüme dönülüyor...");
                    message += " " + Rollback(log, r);
                }
            }
            catch (Exception ex)
            {
                log.Write($"HATA: {ex}");
                message = $"Güncelleme hatası: {ex.Message}. " + Rollback(log, r);
            }

            log.Write(message);
            var result = new UpdateResult(ok, r.FromVersion, r.ToVersion, message, DateTimeOffset.Now);
            File.WriteAllBytes(r.ResultFile, JsonSerializer.SerializeToUtf8Bytes(result, Json.Default.UpdateResult));
            return ok ? 0 : 1;
        }

        private static int RunSetup(Log log, string setup) =>
            Proc.Run(log, setup, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCANCEL", "/GUNCELLEME",
                $"/LOG={Path.ChangeExtension(setup, ".kurulum.log")}"], TimeSpan.FromMinutes(15));

        internal static void StopService(Log log, string name)
        {
            try
            {
                using var sc = new System.ServiceProcess.ServiceController(name);
                if (sc.Status == System.ServiceProcess.ServiceControllerStatus.Stopped) return;
                log.Write($"{name} durduruluyor...");
                if (sc.Status != System.ServiceProcess.ServiceControllerStatus.StopPending) sc.Stop();
                sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromMinutes(2));
                log.Write($"{name} durdu.");
            }
            catch (InvalidOperationException ex) { log.Write($"{name} durdurulamadı: {ex.Message}"); }
            catch (System.ServiceProcess.TimeoutException) { log.Write($"{name} 2 dakikada durmadı."); }
        }

        internal static async Task<bool> WaitHealthyAsync(Log log, string url, string version, TimeSpan timeout)
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var until = DateTime.UtcNow + timeout;
            string? last = null;
            while (DateTime.UtcNow < until)
            {
                try
                {
                    using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
                    last = doc.RootElement.GetProperty("version").GetString();
                    if (last == version)
                    {
                        log.Write($"Sunucu çalışıyor, sürüm {last}.");
                        return true;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { }
                await Task.Delay(TimeSpan.FromSeconds(3));
            }
            log.Write($"Sunucu {timeout.TotalMinutes:0} dakikada {version} sürümüyle açılmadı (son görülen: {last ?? "yanıt yok"}).");
            return false;
        }

        /// <summary>Veritabanını yedekten geri yükler ve eski sürümü kurar. Kullanıcıya gösterilecek özeti döner.</summary>
        private static string Rollback(Log log, ServerUpdateRequest r)
        {
            try
            {
                StopService(log, r.ServiceName);
                // Yeni sürüm tabloları değiştirmiş olabilir: veritabanı tamamen yedekteki hâline döner.
                if (!Database.Replace(log, r.PgBin, r.DbName, r.DbOwner, r.BackupFile))
                    return $"VERİTABANI GERİ YÜKLENEMEDİ. Yedek dosyası: {r.BackupFile}. Lütfen destek alın.";

                if (r.PreviousSetupPath is not { } previous || !File.Exists(previous))
                    return "Veritabanı geri yüklendi ama eski sürümün kurulum dosyası bulunamadı; eski sürümü elle kurun.";
                if (RunSetup(log, previous) != 0 || !WaitHealthyAsync(log, r.HealthUrl, r.FromVersion, TimeSpan.FromMinutes(4)).GetAwaiter().GetResult())
                    return "Veritabanı geri yüklendi ama eski sürüm başlatılamadı; Ana PC'yi yeniden başlatın.";
                return $"Eski sürüme ({r.FromVersion}) dönüldü, veriler güncelleme öncesi hâlinde.";
            }
            catch (Exception ex)
            {
                log.Write($"GERİ ALMA HATASI: {ex}");
                return $"Geri alma başarısız: {ex.Message}. Yedek: {r.BackupFile}";
            }
        }
    }

    internal static class Database
    {
        /// <summary>Veritabanını siler, boş olarak yeniden açar ve yedeği yükler. Bağlantı bilgileri ortam değişkenlerinden (PGHOST, PGPASSWORD...).</summary>
        public static bool Replace(Log log, string pgBin, string dbName, string dbOwner, string backupFile)
        {
            var psql = Path.Combine(pgBin, "psql.exe");
            var restore = Path.Combine(pgBin, "pg_restore.exe");
            var db = dbName.Replace("\"", "");
            var owner = dbOwner.Replace("\"", "");
            var t = TimeSpan.FromMinutes(10);
            return Proc.Run(log, psql, ["-d", "postgres", "-v", "ON_ERROR_STOP=1", "-c", $"DROP DATABASE IF EXISTS \"{db}\" WITH (FORCE);"], t) == 0
                && Proc.Run(log, psql, ["-d", "postgres", "-v", "ON_ERROR_STOP=1", "-c", $"CREATE DATABASE \"{db}\" OWNER \"{owner}\" TEMPLATE template0;"], t) == 0
                && Proc.Run(log, restore, ["-d", db, "--no-owner", "--exit-on-error", backupFile], t) == 0;
        }
    }

    /// <summary>
    /// Yedekten geri yükleme. Sunucu dosyayı açmış (şifreliyse), doğrulamış ve şu anki verinin güvenlik yedeğini almış olarak bizi çağırır.
    /// Yedek yüklenemezse güvenlik yedeği geri konur: veri kaybolmaz.
    /// </summary>
    internal static class Restore
    {
        public static async Task<int> RunAsync(RestoreRequest r)
        {
            var log = new Log(r.LogFile);
            log.Write($"=== Yedekten geri yükleme: {Path.GetFileName(r.BackupFile)} ===");
            await Task.Delay(TimeSpan.FromSeconds(3)); // sunucu, isteği yanıtlayabilsin

            bool ok;
            string message;
            try
            {
                ServerUpdate.StopService(log, r.ServiceName);
                if (Database.Replace(log, r.PgBin, r.DbName, r.DbOwner, r.BackupFile))
                {
                    ok = true;
                    message = "Veriler yedekteki hâline getirildi.";
                }
                else
                {
                    ok = false;
                    log.Write("Yedek yüklenemedi, güvenlik yedeğine dönülüyor...");
                    message = Database.Replace(log, r.PgBin, r.DbName, r.DbOwner, r.SafetyBackupFile)
                        ? "Yedek yüklenemedi; veriler geri yükleme öncesi hâlinde bırakıldı."
                        : $"VERİTABANI GERİ YÜKLENEMEDİ. Güvenlik yedeği: {r.SafetyBackupFile}. Lütfen destek alın.";
                }
            }
            catch (Exception ex)
            {
                ok = false;
                log.Write($"HATA: {ex}");
                message = $"Geri yükleme hatası: {ex.Message}. Güvenlik yedeği: {r.SafetyBackupFile}";
            }

            StartService(log, r.ServiceName);
            if (!await ServerUpdate.WaitHealthyAsync(log, r.HealthUrl, r.Version, TimeSpan.FromMinutes(4)))
            {
                ok = false;
                message += " Sunucu açılmadı; Ana PC'yi yeniden başlatın.";
            }
            log.Write(message);
            File.WriteAllBytes(r.ResultFile, JsonSerializer.SerializeToUtf8Bytes(new RestoreResult(ok, message, DateTimeOffset.Now), Json.Default.RestoreResult));
            return ok ? 0 : 1;
        }

        private static void StartService(Log log, string name)
        {
            try
            {
                using var sc = new System.ServiceProcess.ServiceController(name);
                if (sc.Status is System.ServiceProcess.ServiceControllerStatus.Running or System.ServiceProcess.ServiceControllerStatus.StartPending) return;
                log.Write($"{name} başlatılıyor...");
                sc.Start();
                sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromMinutes(2));
            }
            catch (InvalidOperationException ex) { log.Write($"{name} başlatılamadı: {ex.Message}"); }
            catch (System.ServiceProcess.TimeoutException) { log.Write($"{name} 2 dakikada başlamadı."); }
        }
    }

    /// <summary>
    /// Garson PC (ve Ana PC'deki program) güncellemesi: program kapanınca dosyaları değiştirir.
    /// Önce mevcut dosyalar yedeklenir; kopyalama yarıda kalırsa yedek geri konur. Sonunda program tekrar açılır.
    /// </summary>
    internal static class ClientUpdate
    {
        public static async Task<int> RunAsync(ClientUpdateRequest r)
        {
            var log = new Log(r.LogFile);
            log.Write($"=== Program güncelleniyor: {r.TargetDir} ===");
            try
            {
                using var p = Process.GetProcessById(r.Pid);
                if (!p.WaitForExit(TimeSpan.FromSeconds(60))) { p.Kill(); p.WaitForExit(); }
            }
            catch (ArgumentException) { /* zaten kapanmış */ }
            await Task.Delay(500);

            var ok = false;
            try
            {
                if (Directory.Exists(r.BackupDir)) Directory.Delete(r.BackupDir, true);
                CopyTree(r.TargetDir, r.BackupDir);
                log.Write("Mevcut dosyalar yedeklendi.");
                Mirror(r.SourceDir, r.TargetDir);
                log.Write("Yeni dosyalar kopyalandı.");
                ok = true;
            }
            catch (Exception ex)
            {
                log.Write($"HATA: {ex}");
                try
                {
                    Mirror(r.BackupDir, r.TargetDir);
                    log.Write("Eski dosyalar geri kondu.");
                }
                catch (Exception ex2) { log.Write($"GERİ ALMA HATASI: {ex2}"); }
            }

            try
            {
                Process.Start(new ProcessStartInfo(r.Exe) { UseShellExecute = true, WorkingDirectory = r.TargetDir });
            }
            catch (Exception ex) { log.Write($"Program açılamadı: {ex.Message}"); }

            if (ok)
            {
                TryDelete(r.SourceDir);
                TryDelete(r.BackupDir);
            }
            log.Write(ok ? "Tamamlandı." : "Güncelleme yapılamadı, eski sürüm çalışıyor.");
            return ok ? 0 : 1;
        }

        private static void CopyTree(string from, string to)
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, true);
            }
        }

        /// <summary>Hedefi kaynağın aynısı yapar: dosyaları kopyalar, kaynakta olmayanları siler.</summary>
        private static void Mirror(string from, string to)
        {
            CopyTree(from, to);
            var keep = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(from, f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories))
                if (!keep.Contains(Path.GetRelativePath(to, file)))
                    File.Delete(file);
        }

        private static void TryDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Sürüm hazırlarken kullanılan imza komutları.</summary>
    internal static class Signing
    {
        public static int GenerateKeys(string privatePath, string publicPath)
        {
            if (File.Exists(privatePath)) throw new IOException($"{privatePath} zaten var; üzerine yazılmaz.");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(privatePath))!);
            File.WriteAllText(privatePath, key.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(publicPath, key.ExportSubjectPublicKeyInfoPem());
            Console.WriteLine($"Özel anahtar: {privatePath} (GİZLİ — yedekleyin, depoya koymayın)");
            Console.WriteLine($"Açık anahtar: {publicPath}");
            return 0;
        }

        public static string Sign(string privatePath, byte[] data)
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(File.ReadAllText(privatePath));
            return Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));
        }

        public static int SignFile(string privatePath, string file)
        {
            File.WriteAllText(file + ".sig", Sign(privatePath, File.ReadAllBytes(file)));
            return 0;
        }
    }

    internal static class Packaging
    {
        public static int ClientPackage(string programDir, string outputDir, string version, string privatePath)
        {
            Directory.CreateDirectory(outputDir);
            var zip = Path.Combine(outputDir, "program.zip");
            File.Delete(zip);
            ZipFile.CreateFromDirectory(programDir, zip, CompressionLevel.Optimal, includeBaseDirectory: false);
            var manifest = new ClientPackageManifest(version, "program.zip", Sha256(zip), new FileInfo(zip).Length);
            WriteSigned(Path.Combine(outputDir, "program.json"), JsonSerializer.SerializeToUtf8Bytes(manifest, Json.Default.ClientPackageManifest), privatePath);
            Console.WriteLine($"Garson paketi: {zip} ({manifest.Size / 1024 / 1024} MB)");
            return 0;
        }

        public static int Release(string setup, string version, string notesFile, string privatePath)
        {
            var notes = File.Exists(notesFile) ? File.ReadAllText(notesFile).Trim() : "";
            var manifest = new ReleaseManifest(version, DateTimeOffset.Now, notes, Path.GetFileName(setup), Sha256(setup), new FileInfo(setup).Length);
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(setup))!, "surum.json");
            WriteSigned(path, JsonSerializer.SerializeToUtf8Bytes(manifest, Json.Default.ReleaseManifest), privatePath);
            Console.WriteLine($"Yayın bilgisi: {path}");
            return 0;
        }

        private static void WriteSigned(string path, byte[] bytes, string privatePath)
        {
            File.WriteAllBytes(path, bytes);
            File.WriteAllText(path + ".sig", Signing.Sign(privatePath, bytes));
        }

        private static string Sha256(string file)
        {
            using var s = File.OpenRead(file);
            return Convert.ToHexStringLower(SHA256.HashData(s));
        }
    }
}
