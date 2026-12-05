using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>1.3: QR menü sayfası (statik HTML).</summary>
public class QrMenuTests
{
    private static string Build(params QrMenuCategory[] cats) => QrMenuPage.Build(new QrMenuModel("Lokanta <Ali>", cats));

    [Fact]
    public void Ad_ve_aciklamalar_html_olarak_kacirilir()
    {
        var html = Build(new QrMenuCategory("Tatlı & Kahve", [new("Künefe <script>alert(1)</script>", "\"sıcak\" servis", [("Normal", 150)], false, null)]));
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("Künefe &lt;script&gt;", html);
        Assert.Contains("Lokanta &lt;Ali&gt;", html);
        Assert.Contains("Tatlı &amp; Kahve", html);
        Assert.Contains("&quot;sıcak&quot;", html);
    }

    [Fact]
    public void Tek_porsiyonda_fiyat_satirda_coklu_porsiyonda_liste()
    {
        var html = Build(new QrMenuCategory("Ana Yemek", [
            new("Adana", null, [("Normal", 280)], false, null),
            new("Lahmacun", null, [("Yarım", 45.5m), ("Tam", 1250)], false, null)]));
        Assert.Contains("<h3>Adana</h3><span class=\"price\">280 ₺</span>", html);
        Assert.Contains("<li><span>Yarım</span><span class=\"price\">45,50 ₺</span></li>", html);
        Assert.Contains("<li><span>Tam</span><span class=\"price\">1.250 ₺</span></li>", html);
    }

    [Fact]
    public void Tukenen_urun_isaretlenir_paket_icerigi_yazilir()
    {
        var html = Build(new QrMenuCategory("Menüler", [new("Burger Menü", null, [("Normal", 300)], true, "Burger, Patates (Küçük)")]));
        Assert.Contains("class=\"item out\"", html);
        Assert.Contains("Tükendi", html);
        Assert.Contains("<p class=\"contents\">Burger, Patates (Küçük)</p>", html);
    }

    [Fact]
    public void Bos_kategori_gizlenir_tek_kategoride_menu_cubugu_yok()
    {
        var html = Build(new QrMenuCategory("Boş", []), new QrMenuCategory("Çorbalar", [new("Mercimek", null, [("Normal", 90)], false, null)]));
        Assert.DoesNotContain(">Boş<", html);
        Assert.DoesNotContain("<nav>", html);
        var two = Build(new QrMenuCategory("A", [new("x", null, [("N", 1)], false, null)]), new QrMenuCategory("B", [new("y", null, [("N", 1)], false, null)]));
        Assert.Contains("<nav><a href=\"#k0\">A</a><a href=\"#k1\">B</a></nav>", two);
    }

    [Fact]
    public void Ayni_menu_ayni_sayfayi_uretir()
    {
        // Yayın, sayfa değişmediyse tekrar gönderilmez: içerikte saat gibi değişken bir şey olmamalı
        var cat = new QrMenuCategory("A", [new("x", null, [("N", 1)], false, null)]);
        Assert.Equal(Build(cat), Build(cat));
    }
}
