using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

/// <summary>Ödeme tipleri: Nakit, Kredi Kartı, Multinet, Sodexo, Ticket...</summary>
public class PaymentMethod : Entity, IDeactivatable
{
    public required string Name { get; set; }
    public PaymentKind Kind { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>
/// Ödeme. Bir adisyona birden fazla ödeme yapılabilir (karışık ödeme / hesap bölme).
/// Ödemeler silinmez, iptal edilir (Voided) — kasa hesabı izlenebilir kalsın.
/// </summary>
public class Payment : Entity
{
    public Guid CheckId { get; set; }
    public Check? Check { get; set; }
    public Guid PaymentMethodId { get; set; }
    public PaymentMethod? PaymentMethod { get; set; }
    public Guid CashSessionId { get; set; }
    public CashSession? CashSession { get; set; }
    public decimal Amount { get; set; }
    /// <summary>Nakitte müşteriden alınan (örn. 500 TL).</summary>
    public decimal? ReceivedAmount { get; set; }
    /// <summary>Para üstü.</summary>
    public decimal? ChangeAmount { get; set; }
    /// <summary>Bahşiş: ödemeyle birlikte alınır (çoğunlukla kartla), hesap tutarına dahil değildir. Garsona aittir.</summary>
    public decimal TipAmount { get; set; }
    public PaymentStatus Status { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? VoidedAt { get; set; }
    public Guid? VoidedById { get; set; }
    public string? VoidReason { get; set; }

    /// <summary>Ürün bazlı hesap bölmede bu ödemenin hangi kalemleri kapsadığı.</summary>
    public List<PaymentAllocation> Allocations { get; set; } = [];
}

public class PaymentAllocation
{
    public Guid PaymentId { get; set; }
    public Guid CheckItemId { get; set; }
    public decimal Quantity { get; set; }
}
