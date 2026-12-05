using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

public class Category : Entity, IDeactivatable
{
    public Guid? ParentId { get; set; }
    public Category? Parent { get; set; }
    public required string Name { get; set; }
    /// <summary>Butonun rengi, örn. "#E53935".</summary>
    public string? Color { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Bu kategorideki ürünlerin varsayılan hazırlama yeri (Bar, Mutfak...).</summary>
    public Guid? PreparationStationId { get; set; }
    public PreparationStation? PreparationStation { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
}

public class Product : Entity, IDeactivatable
{
    public Guid CategoryId { get; set; }
    public Category? Category { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string? ImagePath { get; set; }
    /// <summary>Doluysa kategorinin hazırlama yerini ezer (örn. tatlı → tatlıcı).</summary>
    public Guid? PreparationStationId { get; set; }
    public PreparationStation? PreparationStation { get; set; }
    /// <summary>KDV oranı yüzde olarak, örn. 10.</summary>
    public decimal VatRate { get; set; } = 10;
    /// <summary>"Tükendi": tüm ekranlarda soluk görünür, sipariş alınamaz.</summary>
    public bool IsSoldOut { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }

    public List<ProductPortion> Portions { get; set; } = [];
    public List<ProductModifierGroup> ModifierGroups { get; set; } = [];
    public List<RecipeLine> RecipeLines { get; set; } = [];
    /// <summary>Menü paketi (kombo) ise içindeki sabit ürünler. Boşsa normal üründür.</summary>
    public List<ComboComponent> ComboComponents { get; set; } = [];
}

/// <summary>
/// Menü paketinin sabit içeriği: "Burger Menü" = 1 Burger + 1 Patates. Seçmeli kısım (içecek) seçenek grubuyla yapılır:
/// seçenek bir ürüne bağlanır (Modifier.LinkedProductId). Fişte her içerik kendi hazırlama yerine gider, stoktan kendi reçetesi düşer.
/// </summary>
public class ComboComponent : Entity
{
    public Guid ComboProductId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public Guid PortionId { get; set; }
    public ProductPortion? Portion { get; set; }
    public decimal Quantity { get; set; } = 1;
    public int SortOrder { get; set; }
}

/// <summary>
/// Porsiyon: her ürünün en az bir porsiyonu vardır ("Normal").
/// Yarım / Tam / 1,5 gibi seçenekler buradan gelir. Fiyat porsiyona bağlıdır.
/// </summary>
public class ProductPortion : Entity, IDeactivatable
{
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public required string Name { get; set; }
    /// <summary>Reçete çarpanı: yarım porsiyon = 0,5 → stoktan yarım reçete düşer.</summary>
    public decimal RecipeMultiplier { get; set; } = 1;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
    public List<ProductPrice> Prices { get; set; } = [];
}

/// <summary>Fiyat listesi: Salon, Paket, Bahçe, Happy Hour...</summary>
public class PriceList : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public bool IsDefault { get; set; }
    /// <summary>
    /// Saatli fiyat (happy hour): doluysa bu liste sadece bu saatlerde ve günlerde geçerlidir.
    /// O sırada eklenen ürünler, bu listede fiyatı varsa bu fiyattan satılır.
    /// </summary>
    public TimeOnly? ActiveFrom { get; set; }
    public TimeOnly? ActiveTo { get; set; }
    /// <summary>Geçerli günler: bit 0 = Pazartesi … bit 6 = Pazar. 0 = her gün.</summary>
    public int ActiveDays { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
}

public class ProductPrice : Entity
{
    public Guid PortionId { get; set; }
    public ProductPortion? Portion { get; set; }
    public Guid PriceListId { get; set; }
    public PriceList? PriceList { get; set; }
    public decimal Price { get; set; }
}

/// <summary>Seçenek grubu: "Ekstralar", "Pişirme Derecesi", "Çıkarılacaklar"...</summary>
public class ModifierGroup : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public int MinSelect { get; set; }
    /// <summary>0 = sınırsız.</summary>
    public int MaxSelect { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
    public List<Modifier> Modifiers { get; set; } = [];
}

public class Modifier : Entity, IDeactivatable
{
    public Guid GroupId { get; set; }
    public ModifierGroup? Group { get; set; }
    public required string Name { get; set; }
    public decimal PriceDelta { get; set; }
    public int SortOrder { get; set; }

    /// <summary>Stok etkisi (v1.3): "Ekstra peynir" → +30 gr peynir, "Soğansız" → -20 gr soğan.</summary>
    public Guid? StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    public decimal StockQuantityDelta { get; set; }

    /// <summary>Menü paketi seçimi: "Kola" seçeneği Kola ürününe bağlanır → bara gider, stoktan Kola'nın reçetesi düşer.</summary>
    public Guid? LinkedProductId { get; set; }
    public Product? LinkedProduct { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset? DeletedAt { get; set; }
}

public class ProductModifierGroup
{
    public Guid ProductId { get; set; }
    public Guid ModifierGroupId { get; set; }
    public ModifierGroup? ModifierGroup { get; set; }
    public int SortOrder { get; set; }
}
