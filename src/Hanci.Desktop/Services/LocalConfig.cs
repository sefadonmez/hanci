using System.IO;
using System.Text.Json;
using Hanci.Contracts;

namespace Hanci.Desktop.Services;

/// <summary>Bu bilgisayara ait ayarlar: hangi sunucuya bağlanılacağı ve cihaz kimliği. %LocalAppData%\Hanci\client.json</summary>
public sealed class LocalConfig
{
    public string? ServerUrl { get; set; }
    public Guid? TerminalId { get; set; }
    public string TerminalName { get; set; } = Environment.MachineName;
    public TerminalTypeDto TerminalType { get; set; } = TerminalTypeDto.Waiter;

    /// <summary>Cihaz anahtarı (1.4), Windows şifrelemesiyle (DPAPI, bu bilgisayara bağlı). Dosya başka bilgisayara kopyalansa açılmaz.</summary>
    public string? DeviceKeyProtected { get; set; }
    private static readonly byte[] KeyEntropy = "Hanci.Device.v1"u8.ToArray();

    public string? GetDeviceKey()
    {
        if (string.IsNullOrEmpty(DeviceKeyProtected)) return null;
        try
        {
            return System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(
                Convert.FromBase64String(DeviceKeyProtected), KeyEntropy, System.Security.Cryptography.DataProtectionScope.LocalMachine));
        }
        catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    public void SetDeviceKey(string key) => DeviceKeyProtected = Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(
        System.Text.Encoding.UTF8.GetBytes(key), KeyEntropy, System.Security.Cryptography.DataProtectionScope.LocalMachine));

    /// <summary>false (varsayılan): program tam ekran açılır, görev çubuğu da kapanır. true: normal pencere.</summary>
    public bool Windowed { get; set; }

    // Müşteri ekranı (ikinci monitör): bu bilgisayara özel
    public bool CustomerDisplayEnabled { get; set; }
    /// <summary>Windows ekran adı, örn. "\\.\DISPLAY2". Bulunamazsa ana ekran dışındaki ilk ekran kullanılır.</summary>
    public string? CustomerDisplayMonitor { get; set; }
    /// <summary>Boştayken gösterilen yazı (kampanya, hoş geldiniz).</summary>
    public string? CustomerDisplayMessage { get; set; }
    /// <summary>Boştayken gösterilen resim (logo, kampanya görseli). Boşsa restoran adı yazılır.</summary>
    public string? CustomerDisplayImage { get; set; }

    /// <summary>HANCI_CONFIG: geliştirmede ayrı ayar dosyası (kurulu Hancı'nın ayarlarına dokunulmasın).</summary>
    private static readonly string FilePath = Environment.GetEnvironmentVariable("HANCI_CONFIG") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hanci", "client.json");

    public static LocalConfig Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<LocalConfig>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (JsonException)
        {
            return new(); // bozuk dosya: baştan kurulum ekranı
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
