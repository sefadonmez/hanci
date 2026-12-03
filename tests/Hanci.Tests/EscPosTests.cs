using System.Text;
using Hanci.Server.Printing;

namespace Hanci.Tests;

public class EscPosTests
{
    [Fact]
    public void Wrap_splits_on_words_and_indents_continuation()
    {
        var lines = EscPos.Wrap("Adana Kebap ekstra acılı soğansız lütfen", 16, "  ").ToList();

        Assert.All(lines, l => Assert.True(l.Length <= 16, $"'{l}' çok uzun"));
        Assert.Equal("Adana Kebap", lines[0]);
        Assert.StartsWith("  ", lines[1]);
        Assert.Equal("Adana Kebap ekstra acılı soğansız lütfen", string.Join(" ", lines.Select(l => l.Trim())));
    }

    [Fact]
    public void Wrap_breaks_words_longer_than_line()
    {
        var lines = EscPos.Wrap("ÇokUzunBirKelimeBurada", 8, "").ToList();
        Assert.All(lines, l => Assert.True(l.Length <= 8));
        Assert.Equal("ÇokUzunBirKelimeBurada", string.Concat(lines));
    }

    [Fact]
    public void Wrap_keeps_explicit_newlines()
    {
        var lines = EscPos.Wrap("Kebap\n  + Soğansız", 32, "").ToList();
        Assert.Equal(["Kebap", "  + Soğansız"], lines);
    }

    [Fact]
    public void Columns_right_aligns_amount_to_paper_width()
    {
        var doc = new EscPos(80);
        var before = doc.ToArray().Length;
        doc.Columns("2 x Adana Kebap", "900,00");
        var line = Encoding.GetEncoding(857).GetString(doc.ToArray()[before..^1]); // son bayt \n

        Assert.Equal(48, line.Length);
        Assert.EndsWith("900,00", line);
        Assert.StartsWith("2 x Adana Kebap", line);
    }

    [Fact]
    public void Turkish_characters_are_encoded_with_pc857()
    {
        var doc = new EscPos(58);
        var before = doc.ToArray().Length;
        doc.Text("ğış");
        Assert.Equal(new byte[] { 0xA7, 0x8D, 0x9F }, doc.ToArray()[before..]);
    }
}
