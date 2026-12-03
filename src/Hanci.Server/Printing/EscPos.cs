using System.Text;

namespace Hanci.Server.Printing;

/// <summary>
/// Termal yazıcılar için ESC/POS komut üreticisi (Epson uyumlu: Epson, Xprinter, Rongta, Bixolon...).
/// Türkçe karakterler PC857 kod sayfasıyla gönderilir.
/// </summary>
public sealed class EscPos
{
    private readonly List<byte> _bytes = [];
    private readonly Encoding _encoding;
    public int Width { get; }

    static EscPos() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <param name="paperWidthMm">58 veya 80 mm.</param>
    /// <param name="codeTable">Yazıcının PC857 tablo numarası (çoğunda 13).</param>
    public EscPos(int paperWidthMm, int codeTable = 13)
    {
        Width = paperWidthMm <= 58 ? 32 : 48;
        _encoding = Encoding.GetEncoding(857);
        Raw(0x1B, 0x40);                     // ESC @  başlat
        Raw(0x1B, 0x74, (byte)codeTable);    // ESC t  karakter tablosu
    }

    public EscPos Raw(params byte[] bytes) { _bytes.AddRange(bytes); return this; }

    public EscPos Center() => Raw(0x1B, 0x61, 1);
    public EscPos Left() => Raw(0x1B, 0x61, 0);
    public EscPos Bold(bool on = true) => Raw(0x1B, 0x45, (byte)(on ? 1 : 0));

    /// <summary>Normal, çift yükseklik veya çift (en+boy) yazı.</summary>
    public EscPos Size(TextSize size) => Raw(0x1D, 0x21, size switch
    {
        TextSize.Tall => 0x01,
        TextSize.Large => 0x11,
        _ => 0x00,
    });

    /// <summary>Çift genişlikte satıra sığan karakter sayısı yarıya iner.</summary>
    public int WidthFor(TextSize size) => size == TextSize.Large ? Width / 2 : Width;

    public EscPos Text(string text) { _bytes.AddRange(_encoding.GetBytes(text)); return this; }

    public EscPos Line(string text = "") => Text(text).Raw(0x0A);

    /// <summary>Uzun metni satır genişliğine göre kelime kelime böler.</summary>
    public EscPos Wrapped(string text, TextSize size = TextSize.Normal, string indent = "")
    {
        foreach (var line in Wrap(text, WidthFor(size), indent)) Line(line);
        return this;
    }

    public EscPos Separator(char c = '-') => Line(new string(c, Width));

    /// <summary>Sol metin + sağa yaslı tutar: "2 x Adana Kebap ........ 900,00"</summary>
    public EscPos Columns(string left, string right, TextSize size = TextSize.Normal)
    {
        var width = WidthFor(size);
        var maxLeft = width - right.Length - 1;
        var lines = Wrap(left, Math.Max(8, maxLeft), "").ToList();
        for (var i = 0; i < lines.Count - 1; i++) Line(lines[i]);
        var last = lines.Count > 0 ? lines[^1] : "";
        return Line(last + new string(' ', Math.Max(1, width - last.Length - right.Length)) + right);
    }

    public EscPos Feed(int lines = 1) => Raw(0x1B, 0x64, (byte)lines);

    /// <summary>Kağıdı ilerletip keser (kesicisi olmayan yazıcılar komutu yok sayar).</summary>
    public EscPos Cut() => Feed(4).Raw(0x1D, 0x56, 0x42, 0x00);

    /// <summary>Kasa çekmecesini açar (yazıcıya bağlı çekmece için).</summary>
    public EscPos OpenDrawer() => Raw(0x1B, 0x70, 0x00, 0x19, 0xFA);

    public byte[] ToArray() => [.. _bytes];

    public static IEnumerable<string> Wrap(string text, int width, string indent)
    {
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            // Satır başındaki girinti korunur ("  + Soğansız")
            var line = new StringBuilder(paragraph[..(paragraph.Length - paragraph.TrimStart().Length)]);
            var empty = true; // satırda henüz kelime yok

            foreach (var w in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var word = w;
                if (!empty && line.Length + 1 + word.Length > width)
                {
                    yield return line.ToString();
                    line.Clear().Append(indent);
                    empty = true;
                }
                // Satıra hiç sığmayan uzun kelime bölünür
                while (line.Length + word.Length > width)
                {
                    var take = Math.Max(1, width - line.Length);
                    yield return line.Append(word[..take]).ToString();
                    word = word[take..];
                    line.Clear().Append(indent);
                }
                if (!empty) line.Append(' ');
                line.Append(word);
                empty = false;
            }
            yield return line.ToString();
        }
    }
}

public enum TextSize { Normal, Tall, Large }
