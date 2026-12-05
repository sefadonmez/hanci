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
