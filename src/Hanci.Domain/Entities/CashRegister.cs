using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

/// <summary>
/// İş günü. Gece 02:00'de kapanan bir bar için takvim günü yetmez;
/// gün, "Gün Sonu" yapılınca kapanır. Tüm satışlar bir iş gününe bağlıdır.
/// </summary>
public class BusinessDay : Entity
{
    /// <summary>İş gününün ait olduğu tarih (açıldığı gün).</summary>
    public DateOnly Date { get; set; }
    public BusinessDayStatus Status { get; set; }
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public Guid OpenedById { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedById { get; set; }
    /// <summary>Gün içindeki son adisyon numarası (sıradaki numara için).</summary>
    public int LastCheckNo { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>Kasa oturumu: kasiyerin açılış tutarı ile başlayıp sayımla kapattığı vardiya.</summary>
public class CashSession : Entity
{
    public Guid BusinessDayId { get; set; }
    public BusinessDay? BusinessDay { get; set; }
    public Guid TerminalId { get; set; }
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public decimal OpeningAmount { get; set; }
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>Sistemin hesapladığı olması gereken nakit.</summary>
    public decimal? ExpectedCash { get; set; }
    /// <summary>Kasiyerin saydığı nakit.</summary>
    public decimal? CountedCash { get; set; }
    public List<CashMovement> Movements { get; set; } = [];
}

/// <summary>Kasaya para girişi/çıkışı: "Ekmekçiye 300 TL ödendi" gibi.</summary>
public class CashMovement : Entity
{
    public Guid CashSessionId { get; set; }
    public CashMovementType Type { get; set; }
    public decimal Amount { get; set; }
    public required string Reason { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
