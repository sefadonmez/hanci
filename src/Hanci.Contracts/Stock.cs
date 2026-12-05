namespace Hanci.Contracts;

// Stok, reçete, maliyet ve kâr (1.3).
// Miktarlar temel birimde: gram, ml, adet. Ekranda kg / lt olarak gösterilir.

public enum StockUnitDto { Gram = 0, Milliliter = 1, Piece = 2 }
public enum StockMovementTypeDto { Purchase = 0, Sale = 1, Waste = 2, Production = 3, CountAdjustment = 4, SaleReversal = 5 }

/// <summary>Quantity: hareketlerden hesaplanan güncel bakiye. AverageUnitCost: temel birim başına (1 gram).</summary>
public sealed record StockItemDto(Guid Id, string Name, StockUnitDto Unit, bool IsSemiFinished, decimal Quantity, decimal CriticalQuantity,
    decimal AverageUnitCost, decimal RecipeYield, bool IsActive, int RecipeLineCount);

public sealed record SaveStockItemRequest(Guid Id, string Name, StockUnitDto Unit, bool IsSemiFinished, decimal CriticalQuantity, decimal RecipeYield, bool IsActive);

/// <summary>Quantity: net (tabağa giren) miktar. WastePercent: temizleme / pişirme firesi.</summary>
public sealed record RecipeLineDto(Guid StockItemId, decimal Quantity, decimal WastePercent);

/// <summary>Ürün reçetesi (1 "Normal" porsiyon için) veya ara ürün tarifi (RecipeYield birim için).</summary>
public sealed record RecipeDto(IReadOnlyList<RecipeLineDto> Lines);

/// <summary>Ürünün porsiyon başına maliyeti (güncel ortalama maliyetlerle) ve varsayılan fiyatı.</summary>
public sealed record ProductCostDto(Guid ProductId, string ProductName, Guid CategoryId, string CategoryName, bool HasRecipe, bool IsCombo,
    IReadOnlyList<PortionCostDto> Portions);
public sealed record PortionCostDto(Guid PortionId, string Name, decimal Cost, decimal? Price, decimal VatRate)
{
    /// <summary>KDV hariç fiyata göre kâr yüzdesi.</summary>
    public decimal? MarginPercent => Price is { } p && p > 0 ? (p / (1 + VatRate / 100) - Cost) / (p / (1 + VatRate / 100)) * 100 : null;
}

/// <summary>
/// Stok girişi / çıkışı. Purchase: alış (TotalCost = satırın KDV hariç toplam tutarı). Waste: fire / zayi.
/// Production: ara ürün üretimi (hammaddeleri tarife göre düşer).
/// </summary>
public sealed record StockEntryRequest(StockMovementTypeDto Type, IReadOnlyList<StockEntryLine> Lines, string? Note);
public sealed record StockEntryLine(Guid StockItemId, decimal Quantity, decimal? TotalCost);

/// <summary>Sayım: sayılan miktar ile sistem bakiyesi arasındaki fark "sayım farkı" olarak kaydedilir.</summary>
public sealed record StockCountRequest(IReadOnlyList<StockCountLine> Lines, string? Note);
public sealed record StockCountLine(Guid StockItemId, decimal CountedQuantity);
public sealed record StockCountResult(int Changed, decimal LossValue, decimal GainValue);

public sealed record StockMovementDto(Guid Id, DateTimeOffset CreatedAt, Guid StockItemId, string ItemName, StockUnitDto Unit,
    StockMovementTypeDto Type, decimal Quantity, decimal UnitCost, string? Reason, string UserName);

/// <summary>
/// Maliyet ve kâr: kapanmış adisyonlardaki satışlar, satış anındaki maliyetle (stok hareketlerinden).
/// Gelir KDV hariç ve adisyon indirimleri dağıtılmış hâlidir.
/// </summary>
public sealed record ProfitReportDto(DateOnly From, DateOnly To, IReadOnlyList<ProfitLineDto> Lines,
    decimal Revenue, decimal Cost, decimal CancelledCost, decimal ComplimentaryCost, decimal WasteCost, decimal CountDifference,
    int ProductsWithoutRecipe)
{
    public decimal Profit => Revenue - Cost;
    public decimal? MarginPercent => Revenue > 0 ? Profit / Revenue * 100 : null;
}
public sealed record ProfitLineDto(string ProductName, string CategoryName, decimal Quantity, decimal Revenue, decimal Cost, bool HasRecipe)
{
    public decimal Profit => Revenue - Cost;
    public decimal? MarginPercent => Revenue > 0 ? Profit / Revenue * 100 : null;
}

public static class StockUnits
{
    /// <summary>Ekranda gösterilen birim: gram → kg, ml → lt (1000 katı), adet → adet.</summary>
    public static decimal DisplayFactor(StockUnitDto unit) => unit == StockUnitDto.Piece ? 1 : 1000;
    public static string DisplayName(StockUnitDto unit) => unit switch { StockUnitDto.Gram => "kg", StockUnitDto.Milliliter => "lt", _ => "adet" };
    public static string BaseName(StockUnitDto unit) => unit switch { StockUnitDto.Gram => "gr", StockUnitDto.Milliliter => "ml", _ => "adet" };
    public static string Format(decimal baseQuantity, StockUnitDto unit) =>
        $"{baseQuantity / DisplayFactor(unit):#,0.###} {DisplayName(unit)}";
}
