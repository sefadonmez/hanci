using System.Diagnostics;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Hanci.Server.Infrastructure;

/// <summary>
/// Ana PC kurulumu (kurulum programı yönetici olarak çağırır):
///   Hanci.Server.exe kur     → veritabanı, Windows servisleri, güvenlik duvarı. Tekrar çalıştırılabilir (güncellemede de çalışır).
///   Hanci.Server.exe kaldir  → servisleri ve güvenlik duvarı kurallarını kaldırır. Veriler silinmez.
/// Klasörler: program {kurulum}\Sunucu, PostgreSQL {kurulum}\pgsql, veriler %ProgramData%\Hanci.
/// </summary>
public static class ServerSetup
{
    public const string ServerService = "HanciServer";
    public const string PostgresService = "HanciPostgres";
    public const int PostgresPort = 5433; // başka bir PostgreSQL kuruluysa (5432) çakışmasın
    private const string FirewallTcpRule = "Hanci Sunucu (TCP 5080)";
    private const string FirewallUdpRule = "Hanci Kesif (UDP 5081)";

    public static string DataRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hanci");
    /// <summary>Kuruluma özel ayarlar ve şifreler: güncellemede üzerine yazılmasın diye program klasörünün dışında.</summary>
    public static string ConfigFile => Path.Combine(DataRoot, "sunucu.json");

    public static bool IsCommand(string[] args) => args is ["kur" or "kaldir", ..];

    public static async Task<int> RunAsync(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // komut çıktıları (initdb, sc, netsh) OEM kod sayfasında
        Directory.CreateDirectory(DataRoot);
        var log = Path.Combine(DataRoot, "kurulum.log");
        void Log(string m)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {m}";
            Console.WriteLine(line);
            try { File.AppendAllText(log, line + Environment.NewLine, Encoding.UTF8); } catch (IOException) { }
        }

        try
        {
            if (args[0] == "kaldir") Uninstall(Log);
            else await InstallAsync(Log);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"HATA: {ex}");
            return 1;
        }
    }

    private static async Task InstallAsync(Action<string> log)
    {
        var serverDir = AppContext.BaseDirectory.TrimEnd('\\');
        var installDir = Path.GetDirectoryName(serverDir)!;
        var pgBin = Path.Combine(installDir, "pgsql", "bin");
        var dataDir = Path.Combine(DataRoot, "veritabani");
        log($"Kurulum: {installDir}");
        if (!File.Exists(Path.Combine(pgBin, "postgres.exe"))) throw new FileNotFoundException("PostgreSQL dosyaları bulunamadı.", pgBin);

        // Şifreler ve JWT anahtarı burada: sadece SYSTEM ve Yöneticiler okuyabilsin (alt klasörlere miras yoluyla geçer).
        Run(log, "icacls.exe", [DataRoot, "/inheritance:r", "/grant:r", "*S-1-5-18:(OI)(CI)F", "*S-1-5-32-544:(OI)(CI)F", "/C", "/Q"], allowFail: true);

        var config = LoadOrCreateConfig(pgBin, log);
        var superPassword = config["Hanci"]!["PgSuperPassword"]!.GetValue<string>();
        var csb = new NpgsqlConnectionStringBuilder(config["ConnectionStrings"]!["Hanci"]!.GetValue<string>());

        // 1) Veritabanı kümesi (ilk kurulum)
        if (!File.Exists(Path.Combine(dataDir, "PG_VERSION")))
        {
            log("Veritabanı oluşturuluyor...");
            Directory.CreateDirectory(dataDir);
            // initdb yönetici yetkisini bırakarak çalışır: klasöre ve şifre dosyasına kullanıcının kendisi erişebilmeli
            var me = "*" + System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
            Run(log, "icacls.exe", [dataDir, "/grant", me + ":(OI)(CI)F", "/C", "/Q"]);
            var pwFile = Path.GetTempFileName();
            File.WriteAllText(pwFile, superPassword);
            try
            {
                Run(log, Path.Combine(pgBin, "initdb.exe"), ["-D", dataDir, "-U", "postgres", "-E", "UTF8", "--locale=C",
                    "--locale-provider=builtin", "--builtin-locale=C.UTF-8", "--auth=scram-sha-256", "--pwfile", pwFile]);
            }
            finally
            {
                File.Delete(pwFile);
                Run(log, "icacls.exe", [dataDir, "/remove:g", me, "/C", "/Q"], allowFail: true);
            }
        }
        // PostgreSQL servisi NETWORK SERVICE hesabıyla çalışır (yönetici yetkisiyle çalışmayı reddeder)
        Run(log, "icacls.exe", [dataDir, "/grant", "*S-1-5-20:(OI)(CI)M", "/C", "/Q"], allowFail: true);

        // 2) PostgreSQL servisi
        if (!ServiceExists(PostgresService))
        {
            log("PostgreSQL servisi kaydediliyor...");
            Run(log, Path.Combine(pgBin, "pg_ctl.exe"), ["register", "-N", PostgresService, "-U", @"NT AUTHORITY\NetworkService",
                "-D", dataDir, "-S", "auto", "-w", "-o", $"-p {csb.Port} -c listen_addresses=localhost"]);
            Run(log, "sc.exe", ["description", PostgresService, "Hancı veritabanı (PostgreSQL)"], allowFail: true);
        }
        StartService(PostgresService, log);

        // 3) Hancı kullanıcısı ve veritabanı
        var super = new NpgsqlConnectionStringBuilder
        {
            Host = "localhost", Port = csb.Port, Database = "postgres", Username = "postgres", Password = superPassword, Pooling = false,
        };
        await using (var conn = await OpenWithRetryAsync(super.ConnectionString, log))
        {
            var role = csb.Username!;
            var exists = await ScalarAsync(conn, "SELECT 1 FROM pg_roles WHERE rolname = @n", role) is not null;
            // CREATEDB: güncelleme başarısız olursa güncelleyici veritabanını yedekten yeniden oluşturabilsin
            await ExecAsync(conn, $"{(exists ? "ALTER" : "CREATE")} ROLE \"{role}\" WITH LOGIN CREATEDB PASSWORD '{csb.Password}'");
            if (await ScalarAsync(conn, "SELECT 1 FROM pg_database WHERE datname = @n", csb.Database!) is null)
            {
                log("Hancı veritabanı oluşturuluyor...");
                await ExecAsync(conn, $"CREATE DATABASE \"{csb.Database}\" OWNER \"{role}\" TEMPLATE template0");
            }
        }

        // 4) Hancı sunucu servisi (tablolar sunucu ilk açıldığında oluşur)
        var exe = Path.Combine(serverDir, "Hanci.Server.exe");
        if (!ServiceExists(ServerService))
        {
            log("Hancı sunucu servisi kaydediliyor...");
            Run(log, "sc.exe", ["create", ServerService, "binPath=", $"\"{exe}\"", "start=", "auto", "depend=", PostgresService, "DisplayName=", "Hancı Sunucu"]);
        }
        else
        {
            Run(log, "sc.exe", ["config", ServerService, "binPath=", $"\"{exe}\"", "start=", "auto", "depend=", PostgresService]);
        }
        Run(log, "sc.exe", ["description", ServerService, "Hancı restoran sistemi: Ana PC sunucusu"], allowFail: true);
        // Çökerse 5 sn, 10 sn, 30 sn sonra yeniden başlat
        Run(log, "sc.exe", ["failure", ServerService, "reset=", "86400", "actions=", "restart/5000/restart/10000/restart/30000"], allowFail: true);

        // 5) Güvenlik duvarı: sadece yerel ağdan (internetten değil)
        Run(log, "netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallTcpRule}"], allowFail: true, quiet: true);
        Run(log, "netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallUdpRule}"], allowFail: true, quiet: true);
        var port = config["Hanci"]?["Port"]?.GetValue<int>() ?? Contracts.ApiConstants.DefaultPort;
        Run(log, "netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={FirewallTcpRule}", "dir=in", "action=allow", "protocol=TCP",
            $"localport={port}", "remoteip=localsubnet", "profile=any", $"program={exe}"]);
        Run(log, "netsh.exe", ["advfirewall", "firewall", "add", "rule", $"name={FirewallUdpRule}", "dir=in", "action=allow", "protocol=UDP",
            $"localport={Contracts.ApiConstants.DiscoveryPort}", "remoteip=localsubnet", "profile=any", $"program={exe}"]);

        StartService(ServerService, log);
        log("Kurulum tamamlandı.");
    }

    private static void Uninstall(Action<string> log)
    {
        foreach (var name in new[] { ServerService, PostgresService })
        {
            if (!ServiceExists(name)) continue;
            using (var sc = new ServiceController(name))
            {
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    log($"{name} durduruluyor...");
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMinutes(1));
                }
            }
            Run(log, "sc.exe", ["delete", name], allowFail: true);
        }
        Run(log, "netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallTcpRule}"], allowFail: true, quiet: true);
        Run(log, "netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallUdpRule}"], allowFail: true, quiet: true);
        Run(log, "netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={Services.PatronService.FirewallRule}"], allowFail: true, quiet: true);
        log($"Servisler kaldırıldı. Veriler ve yedekler silinmedi: {DataRoot}");
    }

    private static JsonObject LoadOrCreateConfig(string pgBin, Action<string> log)
    {
        JsonObject config;
        if (File.Exists(ConfigFile))
        {
            config = JsonNode.Parse(File.ReadAllText(ConfigFile))!.AsObject();
        }
        else
        {
            log("Ayar dosyası ve şifreler oluşturuluyor...");
            var cs = new NpgsqlConnectionStringBuilder
            {
                Host = "localhost", Port = PostgresPort, Database = "hanci", Username = "hanci", Password = NewPassword(),
            };
            config = new JsonObject
            {
                ["ConnectionStrings"] = new JsonObject { ["Hanci"] = cs.ConnectionString },
                ["Hanci"] = new JsonObject { ["PgSuperPassword"] = NewPassword() },
            };
        }
        var hanci = config["Hanci"]!.AsObject();
        hanci["PgBinFolder"] = pgBin; // kurulum klasörü değişmiş olabilir
        File.WriteAllText(ConfigFile, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return config;
    }

    /// <summary>Sadece harf ve rakam: bağlantı dizesinde ve SQL'de kaçış gerektirmez.</summary>
    private static string NewPassword() =>
        RandomNumberGenerator.GetString("abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789", 32);

    private static bool ServiceExists(string name) =>
        ServiceController.GetServices().Any(s => string.Equals(s.ServiceName, name, StringComparison.OrdinalIgnoreCase));

    private static void StartService(string name, Action<string> log)
    {
        using var sc = new ServiceController(name);
        if (sc.Status == ServiceControllerStatus.Running) return;
        log($"{name} başlatılıyor...");
        if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromMinutes(2));
    }

    private static async Task<NpgsqlConnection> OpenWithRetryAsync(string cs, Action<string> log)
    {
        for (var i = 0; ; i++)
        {
            var conn = new NpgsqlConnection(cs);
            try
            {
                await conn.OpenAsync();
                return conn;
            }
            catch (NpgsqlException) when (i < 30)
            {
                await conn.DisposeAsync();
                if (i == 0) log("Veritabanının açılması bekleniyor...");
                await Task.Delay(1000);
            }
        }
    }

    private static async Task<object?> ScalarAsync(NpgsqlConnection conn, string sql, string name)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("n", name);
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task ExecAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static Encoding OemEncoding =>
        Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);

    /// <param name="quiet">Hata günlüğe yazılmasın (örn. olmayan güvenlik duvarı kuralını silmek).</param>
    private static void Run(Action<string> log, string exe, string[] args, bool allowFail = false, bool quiet = false)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = OemEncoding, StandardErrorEncoding = OemEncoding,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        var output = (stdout.Result + stderr).Trim();
        if (p.ExitCode != 0)
        {
            var message = $"{Path.GetFileName(exe)} {args.FirstOrDefault()} başarısız ({p.ExitCode}): {output}";
            if (!allowFail) throw new InvalidOperationException(message);
            log(message);
        }
    }
}
