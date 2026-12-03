namespace Hanci.Domain;

public enum TerminalType { Main = 0, Waiter = 1, KitchenDisplay = 2 }

public enum TableShape { Square = 0, Round = 1, Rectangle = 2 }

public enum PrinterConnection { Network = 0, WindowsDriver = 1 }

public enum OrderType { DineIn = 0, TakeAway = 1, Delivery = 2 }

public enum CheckStatus { Open = 0, Paid = 1, Cancelled = 2 }

public enum CheckItemStatus
{
    /// <summary>Girildi, henüz mutfağa/bara gönderilmedi.</summary>
    Pending = 0,
    Sent = 1,
    Cancelled = 2
}

public enum DiscountType { Percent = 0, Amount = 1 }

/// <summary>
/// OnAccount: veresiye / cari hesap (müşterinin borcuna yazılır, sonra tahsil edilir).
/// Loyalty: müşterinin sadakat puanıyla ödeme (1 puan = 1 ₺).
/// </summary>
public enum PaymentKind { Cash = 0, Card = 1, MealVoucher = 2, Other = 3, OnAccount = 4, Loyalty = 5 }

/// <summary>Müşteri hesabındaki hareket. Cari (borç) ve puan ayrı defterlerde tutulur.</summary>
public enum CustomerLedger { Account = 0, Points = 1 }

public enum CustomerTransactionType
{
    /// <summary>Veresiye satış: müşterinin borcu artar.</summary>
    Sale = 0,
    /// <summary>Tahsilat: müşteri borcunu öder.</summary>
    Collection = 1,
    /// <summary>Puan kazanımı (hesap kapanınca).</summary>
    PointsEarned = 2,
    /// <summary>Puanla ödeme.</summary>
    PointsSpent = 3,
    /// <summary>İptal edilen ödemenin geri alınması.</summary>
    Reversal = 4,
    /// <summary>Elle düzeltme (yönetici).</summary>
    Adjustment = 5,
}

public enum ReservationStatus { Booked = 0, Arrived = 1, Cancelled = 2, NoShow = 3 }

public enum PaymentStatus { Valid = 0, Voided = 1 }

public enum TicketType { New = 0, Cancel = 1 }

public enum PrintStatus { Queued = 0, Printed = 1, Failed = 2 }

public enum BusinessDayStatus { Open = 0, Closed = 1 }

public enum CashMovementType { In = 0, Out = 1 }

public enum StockUnit { Gram = 0, Milliliter = 1, Piece = 2 }

public enum StockMovementType { Purchase = 0, Sale = 1, Waste = 2, Production = 3, CountAdjustment = 4, SaleReversal = 5 }

/// <summary>Rol yetkileri. Veritabanında metin olarak saklanır, sıra değişse de bozulmaz.</summary>
public enum Permission
{
    TakeOrder,
    CancelSentItem,
    Complimentary,
    ApplyDiscount,
    TakePayment,
    MoveTable,
    ReopenCheck,
    CashInOut,
    CloseBusinessDay,
    ViewReports,
    ManageMenu,
    ManageUsers,
    ManageSettings,
    ManageStock,
    /// <summary>Veresiye satış ve tahsilat, müşteri hesap düzeltmesi.</summary>
    ManageCustomerAccounts,
    /// <summary>Rezervasyon ekleme / düzenleme.</summary>
    ManageReservations
}
