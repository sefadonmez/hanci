using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

// Stok, reçete ve maliyet. Bakiye = hareketlerin toplamı (CurrentQuantity kullanılmaz: eşzamanlı satışlarda çakışma olmasın).

/// <summary>Hammadde veya ara ürün (domates sosu, köfte harcı). Miktarlar temel birimde: gram, ml, adet.</summary>
public class StockItem : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public StockUnit Unit { get; set; }
    /// <summary>Ara ürün: kendi reçetesiyle mutfakta üretilir.</summary>
    public bool IsSemiFinished { get; set; }
    /// <summary>Ağırlıklı ortalama birim maliyet (temel birim başına, örn. 1 gram).</summary>
    public decimal AverageUnitCost { get; set; }
    /// <summary>Kullanılmıyor (v1.0'dan kalma). Bakiye stok hareketlerinin toplamıdır.</summary>
    public decimal CurrentQuantity { get; set; }
    public decimal CriticalQuantity { get; set; }
    /// <summary>Ara ürün tarifi kaç birim verir (örn. tarif 2000 gr sos çıkarır). Reçete satırları bu kadarlık parti içindir.</summary>
    public decimal RecipeYield { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
    public uint RowVersion { get; set; }

    /// <summary>Ara ürün ise reçetesi.</summary>
    public List<RecipeLine> RecipeLines { get; set; } = [];
}

/// <summary>
/// Reçete satırı. Sahibi ya bir satış ürünü (Product) ya da bir ara üründür (StockItem) — ikisinden biri.
/// Ürün reçeteleri 1 "Normal" porsiyon içindir; diğer porsiyonlar çarpanla hesaplanır.
/// Ara ürün reçeteleri bir parti içindir; parti StockItem.RecipeYield kadar ara ürün verir.
/// </summary>
public class RecipeLine : Entity
{
    public Guid? ProductId { get; set; }
    public Guid? SemiFinishedItemId { get; set; }
    public Guid StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    /// <summary>Tabağa giren net miktar.</summary>
    public decimal Quantity { get; set; }
    /// <summary>Fire yüzdesi: 10 → net 180 gr için 200 gr düşülür.</summary>
    public decimal WastePercent { get; set; }
}

/// <summary>Her stok hareketi (alış, satış, zayi, üretim, sayım farkı). Stok bakiyesi bunların toplamıdır.</summary>
public class StockMovement : Entity
{
    public Guid StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    public StockMovementType Type { get; set; }
    /// <summary>Giriş pozitif, çıkış negatif.</summary>
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public string? Reason { get; set; }
    /// <summary>İlgili kayıt: adisyon kalemi, alış faturası satırı vb.</summary>
    public Guid? ReferenceId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
