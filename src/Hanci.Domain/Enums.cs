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

public enum PaymentKind { Cash = 0, Card = 1, MealVoucher = 2, Other = 3 }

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
    ManageStock
}
