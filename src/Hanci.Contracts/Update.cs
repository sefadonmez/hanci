using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Hanci.Contracts;

// ── Güncelleme ────────────────────────────────────────────────────
//
// Yayın klasörü (GitHub Releases veya USB/klasör) şunları içerir:
//   surum.json        → ReleaseManifest (sürüm, notlar, kurulum dosyasının adı ve SHA-256 özeti)
//   surum.json.sig    → surum.json'un imzası (base64, ECDSA P-256 / SHA-256)
//   Hanci-Kurulum-x.y.z.exe
// Kurulum dosyasının bütünlüğü, imzalı surum.json'daki SHA-256 ile doğrulanır.
//
// Garson PC'ler yeni sürümü Ana PC'den alır: /api/update/client/program.json (+ .sig) ve program.zip.

/// <summary>Yayın bilgisi (surum.json).</summary>
public sealed record ReleaseManifest(string Version, DateTimeOffset Date, string Notes, string Setup, string Sha256, long Size);

/// <summary>Garson PC paketi bilgisi (program.json): Ana PC'deki program dosyalarının zip'i.</summary>
public sealed record ClientPackageManifest(string Version, string File, string Sha256, long Size);

public enum UpdatePhaseDto { Idle, Checking, Downloading, Ready, Installing }

public sealed record ReleaseInfoDto(string Version, DateTimeOffset Date, string Notes, long Size);

public sealed record UpdateStatusDto(
    string CurrentVersion, string UpdateUrl, DateTimeOffset? LastCheckAt, string? CheckError,
    ReleaseInfoDto? Available, UpdatePhaseDto Phase, int DownloadPercent, bool ScheduledForDayEnd,
    string? LastResult, bool LastResultOk, DateTimeOffset? LastResultAt, int OpenChecks, bool CanInstall);

public sealed record ApplyUpdateRequest(bool Force);
public sealed record ScheduleUpdateRequest(bool DayEnd);

public static class UpdateFiles
{
    public const string Manifest = "surum.json";
    public const string SignatureSuffix = ".sig";
    public const string ClientManifest = "program.json";
    public const string ClientPackage = "program.zip";
    public const string ClientFolder = "istemci";
    public const string UpdaterExe = "Hanci.Guncelleyici.exe";
    /// <summary>Ana PC kurulum dosyasına verilen parametre: Program klasörüne dokunma, sunucuyu güncelle.</summary>
    public const string SetupUpdateSwitch = "/GUNCELLEME";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
}

public static class AppVersion
{
    /// <summary>Çalışan programın sürümü (Directory.Build.props &gt; Version).</summary>
    public static string Of(Assembly assembly) => assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(current, out var b) && a > b;
}

/// <summary>
/// Güncelleme dosyalarının Hancı'dan geldiğini doğrular. Açık anahtar programa gömülüdür;
/// özel anahtar sadece sürüm hazırlayan bilgisayarda durur (depoda değil). Ücretli sertifika gerekmez.
/// </summary>
public static class UpdateSignature
{
    private static readonly Lazy<string> PublicKeyPem = new(() =>
    {
        using var stream = typeof(UpdateSignature).Assembly.GetManifestResourceStream("Hanci.Contracts.guncelleme-imza.pub.pem")
            ?? throw new InvalidOperationException("Güncelleme açık anahtarı programda bulunamadı.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static bool Verify(byte[] data, string? signatureBase64)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64)) return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(PublicKeyPem.Value);
            return ecdsa.VerifyData(data, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256);
        }
        catch (FormatException) { return false; }
        catch (CryptographicException) { return false; }
    }

    public static string Sha256Hex(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));

    public static string Sha256Hex(string file)
    {
        using var s = File.OpenRead(file);
        return Sha256Hex(s);
    }
}
