namespace Hanci.Contracts;

// İşletme özellikleri (1.2): toplu fiyat, menü içe aktarma, çekmece, yedek, gider,
// Caller ID, cari / puan, bahşiş, mutfak ekranı, rezervasyon, mesai, raporlar.

// ── Toplu fiyat güncelleme ───────────────────────────────────────

public enum BulkPriceModeDto { Percent = 0, Amount = 1 }

/// <summary>
/// Seçilen kategorideki (alt kategoriler dahil; boşsa tüm menü) ürünlerin fiyatını değiştirir.
/// RoundTo: yeni fiyat bu tutarın katına yuvarlanır (0 = yuvarlama yok; 1, 5, 10...).
/// Apply = false: sadece önizleme, hiçbir şey kaydedilmez.
/// </summary>
public sealed record BulkPriceRequest(Guid? CategoryId, Guid PriceListId, BulkPriceModeDto Mode, decimal Value, decimal RoundTo, bool Apply);
public sealed record BulkPriceLine(string Product, string Portion, decimal OldPrice, decimal NewPrice);
public sealed record BulkPriceResult(int Count, IReadOnlyList<BulkPriceLine> Lines, bool Applied);

// ── Menü içe aktarma (Excel) ─────────────────────────────────────

/// <summary>Excel'deki bir satır. Portion boşsa "Normal".</summary>
public sealed record MenuImportRow(int RowNo, string Category, string Product, string? Portion, decimal Price, decimal? VatRate, string? Station, string? Description);
public sealed record MenuImportRequest(IReadOnlyList<MenuImportRow> Rows, Guid? PriceListId, bool Apply);
public sealed record MenuImportResult(int NewCategories, int NewProducts, int NewPortions, int PriceChanges, int Unchanged, IReadOnlyList<string> Warnings, bool Applied);

// ── Yedekleme ────────────────────────────────────────────────────

public sealed record BackupFileDto(string Name, long SizeBytes, DateTimeOffset At);
/// <summary>Yedek durumu: son yedek klasördeki en yeni dosyadan okunur (program yeniden başlasa da görünür).</summary>
public sealed record BackupStatusDto(string Folder, string? CopyFolder, BackupFileDto? Last, string? LastError, string? CopyError,
    DateTimeOffset? LastCopyAt, IReadOnlyList<BackupFileDto> Recent);

// ── Kasa giriş / çıkış listesi (gider defteri) ───────────────────

public sealed record CashMovementDto(Guid Id, CashMovementTypeDto Type, decimal Amount, string Reason, string UserName, DateTimeOffset CreatedAt, string? TerminalName);

// ── Saatli fiyat (happy hour) ────────────────────────────────────

/// <summary>Saatli fiyat listesi: istemci de aynı kuralla ekranda doğru fiyatı gösterir.</summary>
public sealed record PriceScheduleDto(Guid PriceListId, string Name, TimeOnly From, TimeOnly To, int Days);

public static class PriceSchedule
{
    public static readonly string[] DayNames = ["Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz"];

    /// <summary>Gün biti: Pazartesi = 0 … Pazar = 6.</summary>
    public static int DayBit(DayOfWeek d) => d == DayOfWeek.Sunday ? 6 : (int)d - 1;

    /// <summary>
    /// Liste şu an geçerli mi? Gece yarısını geçen aralık desteklenir (22:00-02:00):
    /// gece 01:00, aralığın başladığı günün (dünün) günü sayılır.
    /// </summary>
    public static bool IsActive(TimeOnly from, TimeOnly to, int days, DateTime now)
    {
        var t = TimeOnly.FromDateTime(now);
        bool dayOk(DateTime d) => days == 0 || (days & (1 << DayBit(d.DayOfWeek))) != 0;
        if (from == to) return dayOk(now); // tüm gün
        if (from < to) return t >= from && t < to && dayOk(now);
        return (t >= from && dayOk(now)) || (t < to && dayOk(now.AddDays(-1)));
    }

    public static string Describe(TimeOnly from, TimeOnly to, int days)
    {
        var d = days == 0 || days == 0x7F ? "Her gün" : string.Join(", ", Enumerable.Range(0, 7).Where(i => (days & (1 << i)) != 0).Select(i => DayNames[i]));
        return from == to ? $"{d}, tüm gün" : $"{d}, {from:HH\\:mm}-{to:HH\\:mm}";
    }

    /// <summary>Ürünün şu anki fiyatı: geçerli saatli listede fiyatı varsa o, yoksa adisyonun listesi, yoksa varsayılan liste.</summary>
    public static decimal? PriceOf(IReadOnlyDictionary<Guid, decimal> prices, Guid checkPriceListId, Guid defaultPriceListId,
        IEnumerable<PriceScheduleDto>? schedules, DateTime now)
    {
        foreach (var s in schedules ?? [])
            if (IsActive(s.From, s.To, s.Days, now) && prices.TryGetValue(s.PriceListId, out var happy)) return happy;
        return prices.TryGetValue(checkPriceListId, out var p) ? p : prices.TryGetValue(defaultPriceListId, out var d) ? d : null;
    }
}

// ── Müşteri hesabı: veresiye (cari) ve sadakat puanı ─────────────

public enum CustomerLedgerDto { Account = 0, Points = 1 }
public enum CustomerTransactionTypeDto { Sale = 0, Collection = 1, PointsEarned = 2, PointsSpent = 3, Reversal = 4, Adjustment = 5 }

public sealed record CustomerTransactionDto(Guid Id, CustomerLedgerDto Ledger, CustomerTransactionTypeDto Type, decimal Amount,
    int? CheckNo, string? MethodName, string? Note, string UserName, DateTimeOffset CreatedAt);

public sealed record CustomerAccountDto(Guid CustomerId, string Name, string Phone, decimal AccountBalance, decimal CreditLimit,
    decimal LoyaltyPoints, IReadOnlyList<CustomerTransactionDto> Transactions);

/// <summary>Tahsilat: müşteri borcunu öder. Nakit/kart kasaya bu cihazın kasa oturumuyla girer.</summary>
public sealed record CollectionRequest(decimal Amount, Guid PaymentMethodId, string? Note);
/// <summary>Elle düzeltme (yönetici): Amount pozitifse borç/puan artar, negatifse azalır.</summary>
public sealed record AccountAdjustmentRequest(CustomerLedgerDto Ledger, decimal Amount, string Note);
public sealed record CreditLimitRequest(decimal CreditLimit);

/// <summary>Borcu olan müşteriler (veresiye listesi).</summary>
public sealed record DebtorDto(Guid CustomerId, string Name, string Phone, decimal AccountBalance, decimal CreditLimit, DateTimeOffset? LastSaleAt);

// ── Caller ID ────────────────────────────────────────────────────

/// <summary>Arama bildirimi: santral / cihaz / ekrandan "elle".</summary>
public sealed record IncomingCallRequest(string? Phone, string? Line, string? Source);

/// <summary>Tüm ekranlara giden arama bildirimi.</summary>
public sealed record IncomingCallDto(Guid CallId, string? Phone, string PhoneText, string? Line, DateTimeOffset ReceivedAt,
    CustomerDto? Customer, IReadOnlyList<RecentOrderDto> RecentOrders, decimal LoyaltyPoints, decimal AccountBalance);

/// <summary>Müşterinin önceki siparişi ("aynısını tekrarla").</summary>
public sealed record RecentOrderDto(Guid CheckId, int CheckNo, DateTimeOffset At, OrderTypeDto OrderType, decimal Total, IReadOnlyList<string> Lines);

public sealed record CallLogDto(Guid Id, string? Phone, string PhoneText, string? CustomerName, DateTimeOffset ReceivedAt, string? Source, string? Line,
    Guid? CheckId, int? CheckNo, bool Handled);

/// <summary>Sipariş aramadan açıldıysa arama kaydıyla eşleştirilir.</summary>
public sealed record LinkCallRequest(Guid CheckId);

/// <summary>Önceki siparişin ürünlerini yeni siparişe ekler (o anki fiyatlarla).</summary>
public sealed record RepeatOrderRequest(Guid SourceCheckId);

// ── Mutfak ekranı (KDS) ──────────────────────────────────────────

/// <summary>IsCancelled: satırın tamamı iptal. CancelledQuantity: kısmen iptal edilen adet (örn. 2 siparişin 1'i).</summary>
public sealed record KitchenLineDto(decimal Quantity, string Text, bool IsCancelled, decimal CancelledQuantity = 0);
public sealed record KitchenTicketDto(Guid Id, Guid StationId, string StationName, int CheckNo, string Place, string? CustomerName,
    string WaiterName, bool IsCancel, DateTimeOffset CreatedAt, DateTimeOffset? ReadyAt, IReadOnlyList<KitchenLineDto> Lines, string? CheckNote);
public sealed record KitchenStationDto(Guid Id, string Name);
/// <summary>Garsona: "Masa 5 siparişi hazır".</summary>
public sealed record OrderReadyDto(Guid TicketId, Guid CheckId, int CheckNo, string Place, string StationName, Guid WaiterId);

// ── Rezervasyon ──────────────────────────────────────────────────

public enum ReservationStatusDto { Booked = 0, Arrived = 1, Cancelled = 2, NoShow = 3 }

public sealed record ReservationDto(Guid Id, string CustomerName, string? Phone, int GuestCount, DateTimeOffset At, int DurationMinutes,
    Guid? TableId, string? TableName, string? Note, ReservationStatusDto Status, string CreatedBy);
public sealed record SaveReservationRequest(Guid Id, string CustomerName, string? Phone, int GuestCount, DateTimeOffset At, int DurationMinutes,
    Guid? TableId, string? Note);
public sealed record ReservationStatusRequest(ReservationStatusDto Status);

// ── Mesai (personel giriş / çıkış) ───────────────────────────────

public sealed record ShiftClockRequest(string Pin);
public sealed record ShiftClockResponse(string FullName, bool Started, DateTimeOffset At, TimeSpan? Worked);
public sealed record ShiftDto(Guid Id, string FullName, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, double Hours);
public sealed record OpenShiftDto(Guid UserId, string FullName, DateTimeOffset StartedAt);

// ── Personel ve gelişmiş raporlar ────────────────────────────────

/// <summary>Personel performansı: satış, adisyon, bahşiş, mesai, prim.</summary>
public sealed record StaffReportLine(string FullName, int CheckCount, decimal Sales, decimal Tips, double Hours, decimal Bonus);
public sealed record StaffReportDto(DateOnly From, DateOnly To, decimal BonusPercent, IReadOnlyList<StaffReportLine> Lines, IReadOnlyList<ShiftDto> Shifts);

/// <summary>Yoğunluk ve karşılaştırma: saat, haftanın günü, en az satanlar, önceki dönem.</summary>
public sealed record InsightReportDto(DateOnly From, DateOnly To,
    IReadOnlyList<AmountLine> ByHour, IReadOnlyList<AmountLine> ByWeekday, IReadOnlyList<AmountLine> LeastSold,
    IReadOnlyList<AmountLine> NeverSold, decimal NetSales, int CheckCount, decimal PreviousNetSales, int PreviousCheckCount,
    IReadOnlyList<AmountLine> ByOrderType, decimal AverageCheck, decimal PreviousAverageCheck);

// ── KVKK ─────────────────────────────────────────────────────────

/// <summary>Müşteri verisini silme (anonimleştirme): ad, telefon, adres hem kartta hem geçmiş siparişlerde silinir; tutarlar raporda kalır.</summary>
public sealed record ForgetCustomerRequest(string Reason);
