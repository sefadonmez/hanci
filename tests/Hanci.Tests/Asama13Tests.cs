using Hanci.Contracts;
using Hanci.Domain.Rules;

namespace Hanci.Tests;

/// <summary>1.3: reçeteye göre stok düşme, menü paketi, seçenek etkisi, ara ürün üretimi, ortalama maliyet.</summary>
public class Asama13Tests
{
    private static readonly Guid Burger = Guid.NewGuid(), Fries = Guid.NewGuid(), Cola = Guid.NewGuid(), Combo = Guid.NewGuid();
    private static readonly Guid Meat = Guid.NewGuid(), Bun = Guid.NewGuid(), Potato = Guid.NewGuid(), Cheese = Guid.NewGuid(),
        Onion = Guid.NewGuid(), ColaCan = Guid.NewGuid(), Box = Guid.NewGuid();

    private static readonly Dictionary<Guid, IReadOnlyList<RecipeUse>> Recipes = new()
    {
        [Burger] = [new(Meat, 150, 0), new(Bun, 1, 0), new(Onion, 20, 0)],
        [Fries] = [new(Potato, 180, 10)],          // %10 fire → 200 gr
        [Cola] = [new(ColaCan, 1, 0)],
        [Combo] = [new(Box, 1, 0)],                // paketin kendi ambalajı
    };
    private static readonly Dictionary<Guid, IReadOnlyList<ComboPart>> Combos = new()
    {
        [Combo] = [new(Burger, 1, 1), new(Fries, 0.5m, 1)],   // patates yarım porsiyon
    };

    [Fact]
    public void Fire_yuzdesi_brut_miktari_buyutur()
    {
        Assert.Equal(200m, new RecipeUse(Potato, 180, 10).Gross);
        Assert.Equal(150m, new RecipeUse(Meat, 150, 0).Gross);
    }

    [Fact]
    public void Normal_urun_porsiyon_ve_adetle_carpilir()
    {
        var use = StockConsumption.For(Fries, 1.5m, 2, [], Recipes, Combos);
        Assert.Equal(600m, use[Potato]);           // 200 × 1,5 × 2
        Assert.Single(use);
    }

    [Fact]
    public void Recetesi_olmayan_urun_hicbir_sey_dusmez()
    {
        Assert.Empty(StockConsumption.For(Guid.NewGuid(), 1, 3, [], Recipes, Combos));
    }

    [Fact]
    public void Menu_paketi_icerik_receteleri_ve_kendi_ambalajini_duser()
    {
        var use = StockConsumption.For(Combo, 1, 2, [], Recipes, Combos);
        Assert.Equal(300m, use[Meat]);             // 2 paket × 150
        Assert.Equal(2m, use[Bun]);
        Assert.Equal(200m, use[Potato]);           // 2 × (200 × 0,5)
        Assert.Equal(2m, use[Box]);
    }

    [Fact]
    public void Pakette_secilen_icecek_bagli_urunun_recetesini_duser()
    {
        var use = StockConsumption.For(Combo, 1, 3, [new ModifierUse(null, 0, Cola)], Recipes, Combos);
        Assert.Equal(3m, use[ColaCan]);
    }

    [Fact]
    public void Ekstra_malzeme_eklenir_cikarilan_azaltilir_ama_eksiye_dusmez()
    {
        var use = StockConsumption.For(Burger, 1, 2,
            [new ModifierUse(Cheese, 30, null), new ModifierUse(Onion, -20, null)], Recipes, Combos);
        Assert.Equal(60m, use[Cheese]);            // 2 × 30
        Assert.False(use.ContainsKey(Onion));      // 2 × 20 − 2 × 20 = 0
        var noOnionNoRecipe = StockConsumption.For(Cola, 1, 1, [new ModifierUse(Onion, -20, null)], Recipes, Combos);
        Assert.False(noOnionNoRecipe.ContainsKey(Onion));   // reçetede yoksa eksi kalmaz
    }

    [Fact]
    public void Ara_urun_uretimi_tarif_verimine_gore_olceklenir()
    {
        // Tarif 2000 gr sos verir: 1500 gr domates (%0 fire) + 100 ml yağ; 500 gr sos üretimi
        Guid tomato = Guid.NewGuid(), oil = Guid.NewGuid();
        var use = StockConsumption.ForProduction(500, 2000, [new(tomato, 1500, 0), new(oil, 100, 0)]);
        Assert.Equal(375m, use[tomato]);
        Assert.Equal(25m, use[oil]);
    }

    [Theory]
    [InlineData(10, 2, 10, 4, 3)]     // (10×2 + 10×4) / 20 = 3
    [InlineData(0, 2, 10, 4, 4)]      // stok yoksa yeni fiyat
    [InlineData(-5, 2, 10, 4, 4)]     // eksi stokta yeni fiyat
    [InlineData(10, 2, 0, 4, 2)]      // giriş yoksa değişmez
    public void Agirlikli_ortalama_maliyet(decimal qty, decimal avg, decimal inQty, decimal inCost, decimal expected)
    {
        Assert.Equal(expected, StockConsumption.WeightedAverage(qty, avg, inQty, inCost));
    }

    [Fact]
    public void Kar_yuzdesi_kdv_haric_fiyata_gore()
    {
        // 110 ₺ (%10 KDV dahil) → 100 ₺ net, maliyet 40 → %60
        Assert.Equal(60m, new PortionCostDto(Guid.Empty, "Normal", 40, 110, 10).MarginPercent);
        Assert.Null(new PortionCostDto(Guid.Empty, "Normal", 40, null, 10).MarginPercent);
    }

    [Theory]
    [InlineData(2500, StockUnitDto.Gram, "2,5 kg")]
    [InlineData(750, StockUnitDto.Milliliter, "0,75 lt")]
    [InlineData(12, StockUnitDto.Piece, "12 adet")]
    public void Stok_birimi_ekranda_kg_lt_gosterilir(decimal qty, StockUnitDto unit, string expected)
    {
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        var old = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = tr;
        try { Assert.Equal(expected, StockUnits.Format(qty, unit)); }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }
}
