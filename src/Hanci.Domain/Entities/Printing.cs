using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

public class Printer : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public PrinterConnection Connection { get; set; }
    /// <summary>Ağ yazıcısı ise IP adresi, Windows yazıcısı ise yazıcı adı.</summary>
    public required string Address { get; set; }
    public int Port { get; set; } = 9100;
    /// <summary>Kağıt genişliği mm: 58 veya 80.</summary>
    public int PaperWidthMm { get; set; } = 80;
    /// <summary>Bu yazıcı çalışmazsa fişin gideceği yedek yazıcı.</summary>
    public Guid? FallbackPrinterId { get; set; }
    public Printer? FallbackPrinter { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>Hazırlama yeri: Mutfak, Bar, Tatlı... Siparişler buna göre bölünür.</summary>
public class PreparationStation : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public Guid? PrinterId { get; set; }
    public Printer? Printer { get; set; }
    /// <summary>Mutfak ekranı (KDS) kullanılıyor mu (v1.1).</summary>
    public bool UsesKitchenDisplay { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>
/// Mutfak/bar fişi. Önce kuyruğa yazılır, sonra basılır: yazıcı kapalıysa fiş kaybolmaz.
/// </summary>
public class KitchenTicket : Entity
{
    public Guid CheckId { get; set; }
    public Check? Check { get; set; }
    public Guid StationId { get; set; }
    public PreparationStation? Station { get; set; }
    public TicketType Type { get; set; }
    public Guid CreatedById { get; set; }
    public User? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public PrintStatus PrintStatus { get; set; }
    public int PrintAttempts { get; set; }
    public DateTimeOffset? PrintedAt { get; set; }
    public string? LastError { get; set; }
    /// <summary>Mutfak ekranında "Hazır" denildi (garsona bildirim gider).</summary>
    public DateTimeOffset? ReadyAt { get; set; }
    public Guid? ReadyById { get; set; }
    public List<KitchenTicketLine> Lines { get; set; } = [];
}

public class KitchenTicketLine : Entity
{
    public Guid TicketId { get; set; }
    public Guid CheckItemId { get; set; }
    public CheckItem? CheckItem { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Fişe basılan metin (ürün + porsiyon + seçenekler + not), o anki hâliyle.</summary>
    public required string Text { get; set; }
}
