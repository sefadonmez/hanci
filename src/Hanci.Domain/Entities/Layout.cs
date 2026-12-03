using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

/// <summary>Salon / bölüm: Bahçe, İç Salon, Teras...</summary>
public class Area : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public int SortOrder { get; set; }
    /// <summary>Bu bölümde geçerli fiyat listesi (boşsa varsayılan liste).</summary>
    public Guid? PriceListId { get; set; }
    public PriceList? PriceList { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
    public List<DiningTable> Tables { get; set; } = [];
}

/// <summary>
/// Masa. Doluluk durumu ayrıca saklanmaz: masada açık adisyon varsa doludur.
/// (Veritabanında "bir masada tek açık adisyon" kuralı indeksle garanti edilir.)
/// </summary>
public class DiningTable : Entity, IDeactivatable
{
    public Guid AreaId { get; set; }
    public Area? Area { get; set; }
    public required string Name { get; set; }
    public int Capacity { get; set; } = 4;

    // Salon planındaki konum ve boyut (sürükle-bırak yerleşim için)
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double Width { get; set; } = 100;
    public double Height { get; set; } = 100;
    public TableShape Shape { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset? DeletedAt { get; set; }
}
