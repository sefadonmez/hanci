namespace Hanci.Domain.Rules;

/// <summary>Reçete satırı (hesap için sade hâli). Fire yüzdesi: net 180 gr, fire %10 → 200 gr düşülür.</summary>
public sealed record RecipeUse(Guid StockItemId, decimal Quantity, decimal WastePercent)
{
    public decimal Gross => WastePercent <= 0 ? Quantity : Quantity / (1 - WastePercent / 100m);
}

/// <summary>Menü paketi içeriği: ürün, porsiyon çarpanı, adet.</summary>
public sealed record ComboPart(Guid ProductId, decimal PortionMultiplier, decimal Quantity);

/// <summary>Seçeneğin stok etkisi: doğrudan stok kalemi (ekstra peynir +30 gr) ve/veya bağlı ürün (paket içeceği).</summary>
public sealed record ModifierUse(Guid? StockItemId, decimal StockQuantityDelta, Guid? LinkedProductId);

/// <summary>
/// Bir satışın stoktan ne düşeceğini hesaplar. Veritabanından bağımsızdır (birim testlenir):
/// ürün reçetesi × porsiyon çarpanı × adet + paket içeriklerinin reçeteleri + seçeneklerin etkisi.
/// </summary>
public static class StockConsumption
{
    public static Dictionary<Guid, decimal> For(
        Guid productId, decimal portionMultiplier, decimal quantity,
        IReadOnlyList<ModifierUse> modifiers,
        IReadOnlyDictionary<Guid, IReadOnlyList<RecipeUse>> recipes,
        IReadOnlyDictionary<Guid, IReadOnlyList<ComboPart>> combos)
    {
        var result = new Dictionary<Guid, decimal>();
        void Add(Guid stockItemId, decimal qty)
        {
            if (qty == 0) return;
            result[stockItemId] = result.GetValueOrDefault(stockItemId) + qty;
        }
        void AddRecipe(Guid pid, decimal factor)
        {
            if (recipes.TryGetValue(pid, out var lines))
                foreach (var l in lines) Add(l.StockItemId, l.Gross * factor);
        }

        // Ürünün kendi reçetesi (paketse ambalaj vb.)
        AddRecipe(productId, portionMultiplier * quantity);
        // Paket içeriği: içerik porsiyonu ve adedi, paket porsiyon çarpanından bağımsızdır
        if (combos.TryGetValue(productId, out var parts))
            foreach (var p in parts) AddRecipe(p.ProductId, p.PortionMultiplier * p.Quantity * quantity);
        // Seçenekler: kalem adedi kadar
        foreach (var m in modifiers)
        {
            if (m.StockItemId is { } sid) Add(sid, m.StockQuantityDelta * quantity);
            if (m.LinkedProductId is { } lp) AddRecipe(lp, quantity);
        }
        // "Soğansız" gibi eksi etkiler reçeteden fazla düşürmesin; sıfırlanan malzeme için boş hareket yazılmasın
        foreach (var key in result.Where(kv => kv.Value <= 0).Select(kv => kv.Key).ToList()) result.Remove(key);
        return result;
    }

    /// <summary>Ara ürün üretimi: Q birim üretmek için gereken hammaddeler (tarif RecipeYield birim verir).</summary>
    public static Dictionary<Guid, decimal> ForProduction(decimal quantity, decimal recipeYield, IReadOnlyList<RecipeUse> recipe)
    {
        if (recipeYield <= 0) recipeYield = 1;
        var factor = quantity / recipeYield;
        return recipe.GroupBy(l => l.StockItemId).ToDictionary(g => g.Key, g => g.Sum(l => l.Gross) * factor);
    }

    /// <summary>Ağırlıklı ortalama maliyet. Bakiye eksiye düşmüşse (sayılmadan satılmış) yeni alış fiyatı esas alınır.</summary>
    public static decimal WeightedAverage(decimal currentQty, decimal currentAvg, decimal inQty, decimal inUnitCost)
    {
        if (inQty <= 0) return currentAvg;
        if (currentQty <= 0) return inUnitCost;
        return (currentQty * currentAvg + inQty * inUnitCost) / (currentQty + inQty);
    }
}
