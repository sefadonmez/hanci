using System.Net;
using Hanci.Contracts;
using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>1.4: patron sayfası. Erişim yalnızca bu bilgisayardan veya Tailscale'den; sayfa salt-okunur.</summary>
public class PatronTests
{
    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.101.102.103", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("100.63.255.255", false)]   // 100.64.0.0/10 dışında
    [InlineData("100.128.0.1", false)]
    [InlineData("192.168.1.20", false)]     // restoranın Wi-Fi'si
    [InlineData("10.0.0.5", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("fd7a:115c:a1e0::1", true)] // Tailscale IPv6
    [InlineData("fd7a:115c:a1e1::1", false)]
    [InlineData("::ffff:100.80.1.2", true)] // IPv6 içinde IPv4
    public void Tailscale_adresi_taninir(string ip, bool expected) =>
        Assert.Equal(expected, PatronAccess.IsTailscale(IPAddress.Parse(ip)));

    [Fact]
    public void Sadece_yerel_veya_tailscale_kabul_edilir()
    {
        var ts = IPAddress.Parse("100.80.1.2");
        var me = IPAddress.Parse("100.90.9.9");
        Assert.True(PatronAccess.Accepts(IPAddress.Loopback, IPAddress.Loopback));
        Assert.True(PatronAccess.Accepts(IPAddress.IPv6Loopback, IPAddress.IPv6Loopback));
        Assert.True(PatronAccess.Accepts(ts, me));
        Assert.False(PatronAccess.Accepts(IPAddress.Parse("192.168.1.20"), IPAddress.Parse("192.168.1.10")));
        // Tailscale adresi gibi görünen ama bilgisayarın yerel ağ adresine gelen bağlantı (ör. aynı ağda 100.x kullanan bir cihaz)
        Assert.False(PatronAccess.Accepts(ts, IPAddress.Parse("192.168.1.10")));
        Assert.False(PatronAccess.Accepts(null, me));
    }

    private static PatronModel Model(string name, string product) => new(name, new DateTimeOffset(2026, 12, 6, 15, 30, 0, TimeSpan.FromHours(3)),
        new DayReportDto(Guid.NewGuid(), new DateOnly(2026, 12, 6), DateTimeOffset.UtcNow, null, 3, 5, 1000, 50, 0, 0, 950, 316.67m,
            [new AmountLine("Nakit", 2, 600)], [], [new AmountLine(product, 2, 400)], [new AmountLine("Ali", 3, 950)], [],
            0, 0, 120, 2, []),
        true, [new PatronOpenCheck("Masa 4", "Ali", 240, DateTimeOffset.UtcNow, 2)], [new AmountLine("Paz 6", 0, 950)]);

    [Fact]
    public void Sayfa_kaciris_yapar_ve_form_icermez()
    {
        var html = PatronPage.Build(Model("Lokanta <b>", "Künefe <script>alert(1)</script>"));
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Künefe &lt;script&gt;", html);
        Assert.Contains("Lokanta &lt;b&gt;", html);
        // Salt-okunur: tek form çıkış düğmesi
        Assert.Equal(1, html.Split("<form").Length - 1);
        Assert.Contains("action=\"/patron/cikis\"", html);
    }

    [Fact]
    public void Ozet_rakamlari_ve_dikkat_satirlari_gorunur()
    {
        var html = PatronPage.Build(Model("A", "Adana"));
        Assert.Contains("950,00 ₺", html);
        Assert.Contains("İptal", html);
        Assert.Contains("İndirim", html);
        Assert.Contains("Masa 4", html);
        Assert.Contains("http-equiv=\"refresh\"", html);
    }

    [Fact]
    public void Giris_sayfasi_hatayi_kacirir() =>
        Assert.Contains("&lt;x&gt;", PatronPage.Login("A", "<x>"));
}
