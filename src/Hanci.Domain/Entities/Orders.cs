using Hanci.Domain.Common;

namespace Hanci.Domain.Entities;

/// <summary>
/// Adisyon. Bir masanın (veya paket siparişin) hesabı.
/// Tutar alanları kalemlerden hesaplanıp burada da saklanır: raporlar hızlı çalışsın diye.
/// </summary>
public class Check : Entity
{
    /// <summary>Gün içinde artan adisyon numarası (fişte görünen).</summary>
    public int CheckNo { get; set; }
    public Guid BusinessDayId { get; set; }
    public BusinessDay? BusinessDay { get; set; }
    public OrderType OrderType { get; set; }
    public Guid? TableId { get; set; }
    public DiningTable? Table { get; set; }
    public Guid PriceListId { get; set; }
    public CheckStatus Status { get; set; }
    public int GuestCount { get; set; } = 1;
    public Guid WaiterId { get; set; }
    public User? Waiter { get; set; }
    public string? Note { get; set; }

    // ── Paket servis / gel-al müşteri bilgisi (adisyon anındaki hâli saklanır) ──
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }
    public string? DeliveryAddress { get; set; }
    /// <summary>Adres tarifi: "Eczanenin üstü, zil 3".</summary>
    public string? DeliveryDirections { get; set; }
    /// <summary>Müşterinin kapıda ödeyeceği yöntem (kurye ona göre POS cihazı / bozuk para götürür).</summary>
    public Guid? PlannedPaymentMethodId { get; set; }
    public PaymentMethod? PlannedPaymentMethod { get; set; }
    /// <summary>Nakit ödemede "kaç TL'den para üstü".</summary>
    public decimal? ChangeFor { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public Guid? CourierId { get; set; }
    public User? Courier { get; set; }

    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedById { get; set; }
    /// <summary>Hesap fişi basıldıysa masa "hesap istendi" rengine döner.</summary>
    public DateTimeOffset? BillPrintedAt { get; set; }

    public decimal Subtotal { get; set; }
    public decimal DiscountTotal { get; set; }
    public decimal ServiceChargeTotal { get; set; }
    public decimal CoverChargeTotal { get; set; }
    public decimal Total { get; set; }
    public decimal PaidTotal { get; set; }

    /// <summary>İki garson aynı anda aynı masayı değiştirirse çakışmayı yakalar (PostgreSQL xmin).</summary>
    public uint RowVersion { get; set; }

    public List<CheckItem> Items { get; set; } = [];
    public List<CheckDiscount> Discounts { get; set; } = [];
    public List<Payment> Payments { get; set; } = [];
}

/// <summary>
/// Adisyon kalemi. Ürün adı, porsiyon, fiyat ve KDV satış anındaki hâliyle kopyalanır:
/// menüde fiyat değişse de geçmiş adisyonlar değişmez.
/// </summary>
public class CheckItem : Entity
{
    public Guid CheckId { get; set; }
    public Check? Check { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public Guid PortionId { get; set; }

    public required string ProductName { get; set; }
    public required string PortionName { get; set; }
    public decimal Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal ModifiersTotal { get; set; }
    public decimal LineTotal { get; set; }
    public decimal VatRate { get; set; }
    public string? Note { get; set; }

    public Guid? PreparationStationId { get; set; }
    public CheckItemStatus Status { get; set; }
    public Guid WaiterId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentAt { get; set; }

    // İkram: kalem hesapta görünür ama tutarı 0'dır; sebep ve onay kaydedilir.
    public bool IsComplimentary { get; set; }

    // İptal / ikram bilgileri (yönetici onaylı)
    public DateTimeOffset? CancelledAt { get; set; }
    public Guid? CancelledById { get; set; }
    public string? Reason { get; set; }
    public Guid? ApprovedById { get; set; }

    /// <summary>Masa taşıma/aktarma ile geldiyse kaynak adisyon.</summary>
    public Guid? TransferredFromCheckId { get; set; }

    /// <summary>
    /// Kısmi iptal / ikram / aktarma ile bir kalemden ayrıldıysa ilk kalem. Stok hareketleri ilk kaleme bağlıdır;
    /// maliyet raporu aileyi (ilk kalem + ayrılanlar) birlikte hesaplar.
    /// </summary>
    public Guid? SourceItemId { get; set; }

    public List<CheckItemModifier> Modifiers { get; set; } = [];
}

public class CheckItemModifier : Entity
{
    public Guid CheckItemId { get; set; }
    public Guid ModifierId { get; set; }
    public required string Name { get; set; }
    public decimal PriceDelta { get; set; }
}

public class CheckDiscount : Entity
{
    public Guid CheckId { get; set; }
    public DiscountType Type { get; set; }
    /// <summary>Yüzde ise 10 = %10, tutar ise TL.</summary>
    public decimal Value { get; set; }
    /// <summary>Hesaplanan indirim tutarı (TL).</summary>
    public decimal Amount { get; set; }
    public string? Reason { get; set; }
    public Guid AppliedById { get; set; }
    public Guid? ApprovedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Paket servis müşterisi. Telefon numarasıyla bulunur; bir sonraki siparişte bilgiler otomatik gelir.</summary>
public class Customer : Entity, ISoftDeletable
{
    public required string Name { get; set; }
    /// <summary>Sadece rakamlar, başında 0 olmadan: 5321234567.</summary>
    public required string Phone { get; set; }
    public string? Address { get; set; }
    public string? Directions { get; set; }
    public string? Note { get; set; }
    public int OrderCount { get; set; }
    public DateTimeOffset? LastOrderAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>Cari hesap bakiyesi: pozitifse müşterinin restorana borcu (veresiye).</summary>
    public decimal AccountBalance { get; set; }
    /// <summary>Cari hesap limiti (₺). 0 = veresiye verilmez.</summary>
    public decimal CreditLimit { get; set; }
    /// <summary>Sadakat puanı (1 puan = 1 ₺).</summary>
    public decimal LoyaltyPoints { get; set; }
    /// <summary>KVKK: müşteri, bilgilerinin sipariş için saklanmasına onay verdi (sözlü onay da kaydedilir).</summary>
    public DateTimeOffset? ConsentAt { get; set; }
    public uint RowVersion { get; set; }
}

/// <summary>
/// Müşteri hesap hareketi: veresiye satış, tahsilat, puan kazanma/harcama.
/// Bakiye bu hareketlerin toplamıdır; Customer üzerindeki bakiye hızlı okuma içindir.
/// </summary>
public class CustomerTransaction : Entity
{
    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public CustomerLedger Ledger { get; set; }
    public CustomerTransactionType Type { get; set; }
    /// <summary>Bakiyeye etkisi: borç/puan artışı pozitif, azalış negatif.</summary>
    public decimal Amount { get; set; }
    public Guid? CheckId { get; set; }
    public Guid? PaymentId { get; set; }
    /// <summary>Tahsilat kasaya girdiyse o kasa oturumu.</summary>
    public Guid? CashSessionId { get; set; }
    public Guid? PaymentMethodId { get; set; }
    public string? Note { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Gelen telefon araması (Caller ID). Siparişe dönüşmeyenler "siparişsiz aramalar" listesinde görünür.</summary>
public class CallLog : Entity
{
    /// <summary>Normalleştirilmiş numara (5321234567). Gizli numarada boş.</summary>
    public string? Phone { get; set; }
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Aramayı bildiren kaynak: cihaz, santral, "Elle" vb.</summary>
    public string? Source { get; set; }
    /// <summary>Hat numarası (çok hatlı cihazlarda).</summary>
    public string? Line { get; set; }
    /// <summary>Bu aramadan açılan sipariş.</summary>
    public Guid? CheckId { get; set; }
    /// <summary>"İlgilenildi" işareti: siparişsiz aramalar listesinden kalkar.</summary>
    public DateTimeOffset? HandledAt { get; set; }
    public Guid? HandledById { get; set; }
}

/// <summary>Masa rezervasyonu.</summary>
public class Reservation : Entity
{
    public required string CustomerName { get; set; }
    public string? Phone { get; set; }
    public Guid? CustomerId { get; set; }
    public int GuestCount { get; set; } = 2;
    public DateTimeOffset At { get; set; }
    /// <summary>Masanın ayrılacağı süre (dakika).</summary>
    public int DurationMinutes { get; set; } = 120;
    public Guid? TableId { get; set; }
    public DiningTable? Table { get; set; }
    public string? Note { get; set; }
    public ReservationStatus Status { get; set; }
    public Guid CreatedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
}
