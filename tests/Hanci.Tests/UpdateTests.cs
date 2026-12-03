using Hanci.Contracts;

namespace Hanci.Tests;

/// <summary>
/// Güncelleme güvenliği: sadece imzası tutan dosya kabul edilir.
/// Ornekler/imzali-ornek.json, programa gömülü açık anahtarın eşi olan özel anahtarla imzalanmıştır.
/// Anahtar değişirse: Hanci.Guncelleyici imzala &lt;ozel.pem&gt; Ornekler/imzali-ornek.json
/// </summary>
public class UpdateTests
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Ornekler", name);

    [Fact]
    public void Signed_file_is_accepted()
    {
        var data = File.ReadAllBytes(Sample("imzali-ornek.json"));
        Assert.True(UpdateSignature.Verify(data, File.ReadAllText(Sample("imzali-ornek.json.sig"))));
    }

    [Fact]
    public void Changed_file_is_rejected()
    {
        var data = File.ReadAllBytes(Sample("imzali-ornek.json"));
        data[^3] ^= 1; // tek bir bit bile değişse
        Assert.False(UpdateSignature.Verify(data, File.ReadAllText(Sample("imzali-ornek.json.sig"))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bu-base64-degil!")]
    [InlineData("AAAA")]
    public void Missing_or_garbage_signature_is_rejected(string? signature)
    {
        Assert.False(UpdateSignature.Verify(File.ReadAllBytes(Sample("imzali-ornek.json")), signature));
    }

    [Theory]
    [InlineData("1.1.0", "1.0.0", true)]
    [InlineData("1.10.0", "1.9.0", true)]   // metin değil sayı karşılaştırması
    [InlineData("2.0.0", "1.99.99", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0", "1.1.0", false)]
    [InlineData("bozuk", "1.0.0", false)]
    [InlineData("1.1.0.kurulum", "1.0.0", false)]
    public void Version_comparison(string candidate, string current, bool newer) =>
        Assert.Equal(newer, AppVersion.IsNewer(candidate, current));
}
