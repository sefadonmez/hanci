namespace Hanci.Contracts;

// Sunucu (Ana PC) ile istemciler (kasa, garson) arasındaki veri modelleri.
// Enum'lar burada ayrıca tanımlıdır: istemci veritabanı katmanını tanımak zorunda kalmasın.

public enum OrderTypeDto { DineIn = 0, TakeAway = 1, Delivery = 2 }
public enum CheckStatusDto { Open = 0, Paid = 1, Cancelled = 2 }
public enum CheckItemStatusDto { Pending = 0, Sent = 1, Cancelled = 2 }
public enum DiscountTypeDto { Percent = 0, Amount = 1 }
public enum TableStateDto { Free = 0, Occupied = 1, BillRequested = 2 }
public enum TableShapeDto { Square = 0, Round = 1, Rectangle = 2 }
public enum CashMovementTypeDto { In = 0, Out = 1 }
/// <summary>OnAccount: veresiye (cari). Loyalty: sadakat puanı. İkisi de sadece müşterisi olan hesapta kullanılır.</summary>
public enum PaymentKindDto { Cash = 0, Card = 1, MealVoucher = 2, Other = 3, OnAccount = 4, Loyalty = 5 }
public enum PrinterConnectionDto { Network = 0, WindowsDriver = 1 }
public enum TerminalTypeDto { Main = 0, Waiter = 1, KitchenDisplay = 2 }

public sealed record ApiError(string Message);
/// <summary>Bilgi mesajı dönen işlemler (örn. silme sonucu).</summary>
public sealed record MessageDto(string Message);

public static class ApiConstants
{
    public const int DefaultPort = 5080;
    public const int DiscoveryPort = 5081;
    public const string DiscoveryRequest = "HANCI_DISCOVER_V1";
    public const string TerminalHeader = "X-Hanci-Terminal";
    /// <summary>Cihaz anahtarı (1.4): onaylı cihaz olduğunu kanıtlar. Giriş ve mesai PIN'i sadece onaylı cihazdan kabul edilir.</summary>
    public const string DeviceKeyHeader = "X-Hanci-Device";
    public const string HubPath = "/hubs/pos";
}

/// <summary>SignalR ile sunucudan tüm ekranlara giden anlık bildirimler.</summary>
public static class HubEvents
{
    public const string TablesChanged = "TablesChanged";
    public const string CheckChanged = "CheckChanged";       // (Guid checkId)
    public const string MenuChanged = "MenuChanged";
    public const string DayChanged = "DayChanged";
    public const string PrintFailed = "PrintFailed";         // (string message)
    public const string ServerUpdating = "ServerUpdating";   // (string newVersion): Ana PC güncelleniyor
    public const string ServerRestoring = "ServerRestoring"; // (string fileName): Ana PC yedekten geri yükleniyor
    public const string IncomingCall = "IncomingCall";       // (IncomingCallDto): telefon çalıyor (Caller ID)
    public const string KitchenChanged = "KitchenChanged";   // mutfak ekranı fişleri değişti
    public const string OrderReady = "OrderReady";           // (OrderReadyDto): mutfak "hazır" dedi
    public const string ReservationsChanged = "ReservationsChanged";
    public const string StockChanged = "StockChanged";       // stok hareketi oldu (kritik stok sayısı yenilensin)
}

// ── Bağlantı ve giriş ─────────────────────────────────────────────

public sealed record ServerInfo(string RestaurantName, int Port, string Version);
/// <summary>DeviceKey: cihazın kayıtlı anahtarı (varsa). TerminalId: 1.4 öncesinden kalan cihaz, anahtarını alırken eski kimliğini kanıtlar.</summary>
public sealed record RegisterTerminalRequest(string Name, TerminalTypeDto Type, string? DeviceKey = null, Guid? TerminalId = null);
/// <summary>NewDeviceKey: sadece ilk kayıtta bir kez döner; cihaz saklar. Approved=false: yönetici onayı bekleniyor.</summary>
public sealed record TerminalInfo(Guid Id, string Name, TerminalTypeDto Type, string? NewDeviceKey = null, bool Approved = true);
public sealed record StaffTile(Guid Id, string FullName, string RoleName);
public sealed record LoginRequest(string Pin);
/// <summary>UsesDefaultPin: kurulumla gelen yönetici PIN'i (1234) hâlâ kullanılıyor.</summary>
public sealed record LoginResponse(string Token, UserInfo User, bool UsesDefaultPin = false);
public sealed record UserInfo(Guid Id, string FullName, string RoleName, IReadOnlyList<string> Permissions);

// ── Salon ve masalar ──────────────────────────────────────────────

public sealed record AreaDto(Guid Id, string Name, int SortOrder, IReadOnlyList<TableDto> Tables);

public sealed record TableDto(
    Guid Id, Guid AreaId, string Name, int Capacity,
    double PosX, double PosY, double Width, double Height, TableShapeDto Shape,
    TableStateDto State, Guid? OpenCheckId, decimal? OpenTotal, string? WaiterName,
    DateTimeOffset? OpenedAt, int? GuestCount, string? ReservationText = null);

// ── Menü ──────────────────────────────────────────────────────────

public sealed record MenuDto(
    Guid DefaultPriceListId,
    IReadOnlyList<CategoryDto> Categories,
    IReadOnlyList<ProductDto> Products,
    IReadOnlyList<ModifierGroupDto> ModifierGroups,
    IReadOnlyList<PriceScheduleDto>? Schedules = null);

public sealed record CategoryDto(Guid Id, Guid? ParentId, string Name, string? Color, int SortOrder);

public sealed record ProductDto(
    Guid Id, Guid CategoryId, string Name, string? Description, string? ImagePath,
    bool IsSoldOut, int SortOrder, IReadOnlyList<PortionDto> Portions, IReadOnlyList<Guid> ModifierGroupIds);

/// <summary>Prices: fiyat listesi Id → fiyat.</summary>
public sealed record PortionDto(Guid Id, string Name, IReadOnlyDictionary<Guid, decimal> Prices);

public sealed record ModifierGroupDto(Guid Id, string Name, int MinSelect, int MaxSelect, IReadOnlyList<ModifierDto> Modifiers);
public sealed record ModifierDto(Guid Id, string Name, decimal PriceDelta);

// ── Adisyon ───────────────────────────────────────────────────────

public sealed record CheckDto(
    Guid Id, int CheckNo, OrderTypeDto OrderType, Guid? TableId, string? TableName,
    int GuestCount, string WaiterName, CheckStatusDto Status, string? Note,
    DateTimeOffset OpenedAt, DateTimeOffset? BillPrintedAt, Guid PriceListId,
    decimal Subtotal, decimal DiscountTotal, decimal ServiceChargeTotal, decimal CoverChargeTotal,
    decimal Total, decimal PaidTotal, decimal Remaining, uint Version,
    IReadOnlyList<CheckItemDto> Items, IReadOnlyList<DiscountDto> Discounts, IReadOnlyList<PaymentDto> Payments,
    DeliveryDto? Delivery = null);

public sealed record CheckItemDto(
    Guid Id, Guid ProductId, string ProductName, string PortionName, decimal Quantity,
    decimal UnitPrice, decimal ModifiersTotal, decimal LineTotal, CheckItemStatusDto Status,
    bool IsComplimentary, string? Note, IReadOnlyList<string> Modifiers, decimal PaidQuantity,
    DateTimeOffset CreatedAt, string? Reason);

public sealed record DiscountDto(Guid Id, DiscountTypeDto Type, decimal Value, decimal Amount, string? Reason);
public sealed record PaymentDto(Guid Id, string MethodName, decimal Amount, decimal? ChangeAmount, bool IsVoided, DateTimeOffset CreatedAt,
    decimal Tip = 0, PaymentKindDto Kind = PaymentKindDto.Cash);

public sealed record OpenCheckRequest(Guid? TableId, OrderTypeDto OrderType, int GuestCount, DeliveryInfo? Delivery = null);

// ── Paket servis / gel-al müşteri ────────────────────────────────

/// <summary>Sipariş alırken girilen müşteri bilgisi. Paket serviste ad, telefon ve adres zorunlu.</summary>
/// <summary>Consent: KVKK onayı alındı (null = değişiklik yok).</summary>
public sealed record DeliveryInfo(string? Name, string? Phone, string? Address, string? Directions, Guid? PaymentMethodId, decimal? ChangeFor, bool? Consent = null);
/// <summary>Adisyondaki müşteri / teslimat bilgisi.</summary>
public sealed record DeliveryDto(
    Guid? CustomerId, string? Name, string? Phone, string? Address, string? Directions,
    Guid? PaymentMethodId, string? PaymentMethodName, decimal? ChangeFor,
    DateTimeOffset? DispatchedAt, string? CourierName, int CustomerOrderCount,
    decimal LoyaltyPoints = 0, decimal AccountBalance = 0, decimal CreditLimit = 0, bool HasConsent = false);
public sealed record CustomerDto(Guid Id, string Name, string Phone, string? Address, string? Directions, string? Note, int OrderCount, DateTimeOffset? LastOrderAt);
public sealed record DispatchRequest(Guid? CourierId);
public sealed record NewItem(Guid ProductId, Guid PortionId, decimal Quantity, IReadOnlyList<Guid> ModifierIds, string? Note);
/// <summary>SendNow: eklenen ve bekleyen tüm ürünler hemen mutfağa/bara gönderilir.</summary>
public sealed record AddItemsRequest(IReadOnlyList<NewItem> Items, bool SendNow);
public sealed record ItemQuantity(Guid ItemId, decimal Quantity);
/// <summary>ApproverPin: yetkisi olmayan personel için yetkili kişinin PIN'i.</summary>
public sealed record CancelItemsRequest(IReadOnlyList<ItemQuantity> Items, string Reason, string? ApproverPin);
public sealed record ComplimentaryRequest(IReadOnlyList<ItemQuantity> Items, string Reason, string? ApproverPin);
public sealed record DiscountRequest(DiscountTypeDto Type, decimal Value, string? Reason, string? ApproverPin);
public sealed record ApprovalRequest(string? Reason, string? ApproverPin);
public sealed record UpdateCheckRequest(int GuestCount, string? Note);
public sealed record MoveTableRequest(Guid TargetTableId);
public sealed record TransferItemsRequest(IReadOnlyList<ItemQuantity> Items, Guid TargetTableId);
/// <summary>Items doluysa ürün bazlı hesap bölme: tutar bu kalemlerin payıdır.</summary>
/// <summary>Tip: bahşiş (hesaba dahil değil). ApproverPin: veresiye için yetkili kişinin PIN'i.</summary>
public sealed record PaymentRequest(Guid PaymentMethodId, decimal Amount, decimal? ReceivedAmount, IReadOnlyList<ItemQuantity>? Items,
    decimal? Tip = null, string? ApproverPin = null);
public sealed record ShareRequest(IReadOnlyList<ItemQuantity> Items);
public sealed record ShareResponse(decimal Amount);

// ── Kasa ve gün sonu ──────────────────────────────────────────────

public sealed record DayStatusDto(Guid? BusinessDayId, DateOnly? Date, DateTimeOffset? OpenedAt, CashSessionDto? MySession, int OpenCheckCount);
public sealed record CashSessionDto(Guid Id, string UserName, decimal OpeningAmount, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, decimal? ExpectedCash, decimal? CountedCash);
public sealed record OpenSessionRequest(decimal OpeningAmount);
public sealed record CashMovementRequest(CashMovementTypeDto Type, decimal Amount, string Reason);
public sealed record CloseSessionRequest(decimal CountedCash);

public sealed record SessionSummaryDto(
    Guid SessionId, string UserName, decimal OpeningAmount, decimal CashSales, decimal CashIn, decimal CashOut,
    decimal ExpectedCash, decimal? CountedCash, decimal? Difference, IReadOnlyList<AmountLine> PaymentsByMethod,
    decimal CashTips = 0, decimal CashCollections = 0);

public sealed record AmountLine(string Name, decimal Quantity, decimal Amount);

/// <summary>Gün sonu (Z) raporu. Resmî mali rapor değildir; yazarkasa Z raporu ayrıdır.</summary>
public sealed record DayReportDto(
    Guid BusinessDayId, DateOnly Date, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt,
    int CheckCount, int GuestCount, decimal GrossSales, decimal DiscountTotal, decimal ServiceChargeTotal,
    decimal CoverChargeTotal, decimal NetSales, decimal AverageCheck,
    IReadOnlyList<AmountLine> PaymentsByMethod, IReadOnlyList<AmountLine> SalesByCategory,
    IReadOnlyList<AmountLine> TopProducts, IReadOnlyList<AmountLine> SalesByWaiter, IReadOnlyList<AmountLine> VatBreakdown,
    decimal ComplimentaryTotal, int ComplimentaryCount, decimal CancelledTotal, int CancelledCount,
    IReadOnlyList<SessionSummaryDto> CashSessions,
    IReadOnlyList<AmountLine>? TipsByWaiter = null, IReadOnlyList<CashMovementDto>? CashMovements = null,
    decimal AccountSales = 0, decimal AccountCollections = 0, decimal PointsEarned = 0, decimal PointsSpent = 0);

public sealed record DateRangeReportDto(DateOnly From, DateOnly To, decimal NetSales, int CheckCount, IReadOnlyList<AmountLine> SalesByDay,
    IReadOnlyList<AmountLine> TopProducts, IReadOnlyList<AmountLine> PaymentsByMethod);

public sealed record AuditEntryDto(DateTimeOffset At, string? UserName, string Action, string? Details);

// ── Yönetim (Admin) ───────────────────────────────────────────────

public sealed record AdminCategory(Guid Id, Guid? ParentId, string Name, string? Color, int SortOrder, Guid? PreparationStationId, bool IsActive);

public sealed record AdminProduct(
    Guid Id, Guid CategoryId, string Name, string? Description, string? ImagePath, Guid? PreparationStationId,
    decimal VatRate, bool IsSoldOut, int SortOrder, bool IsActive,
    IReadOnlyList<AdminPortion> Portions, IReadOnlyList<Guid> ModifierGroupIds,
    IReadOnlyList<AdminComboComponent>? ComboComponents = null);

/// <summary>Menü paketi içeriği (null gönderilirse içerik değişmez).</summary>
public sealed record AdminComboComponent(Guid ProductId, Guid PortionId, decimal Quantity);

public sealed record AdminPortion(Guid Id, string Name, decimal RecipeMultiplier, int SortOrder, IReadOnlyDictionary<Guid, decimal> Prices);

public sealed record AdminModifierGroup(Guid Id, string Name, int MinSelect, int MaxSelect, bool IsActive, IReadOnlyList<AdminModifier> Modifiers);
/// <summary>LinkedProductId: menü paketi seçimi (bu seçenek o ürün olarak hazırlanır, stoktan onun reçetesi düşer).
/// StockItemId / StockQuantityDelta: ekstra malzeme (+30 gr peynir) veya çıkarılan (-20 gr soğan).</summary>
public sealed record AdminModifier(Guid Id, string Name, decimal PriceDelta, int SortOrder, bool IsActive,
    Guid? LinkedProductId = null, Guid? StockItemId = null, decimal StockQuantityDelta = 0);

public sealed record AdminArea(Guid Id, string Name, int SortOrder, Guid? PriceListId, bool IsActive);
public sealed record AdminTable(Guid Id, Guid AreaId, string Name, int Capacity, double PosX, double PosY, double Width, double Height, TableShapeDto Shape, bool IsActive);

public sealed record AdminUser(Guid Id, string FullName, string Username, Guid RoleId, bool IsActive, string? NewPin, string? NewPassword);
public sealed record AdminRole(Guid Id, string Name, IReadOnlyList<string> Permissions);

public sealed record AdminPrinter(Guid Id, string Name, PrinterConnectionDto Connection, string Address, int Port, int PaperWidthMm, Guid? FallbackPrinterId, bool IsActive);
public sealed record AdminStation(Guid Id, string Name, Guid? PrinterId, bool IsActive, bool UsesKitchenDisplay = false);
public sealed record AdminPaymentMethod(Guid Id, string Name, PaymentKindDto Kind, int SortOrder, bool IsActive);
/// <summary>Müşteri kartı. OrderCount / TotalSpent / LastOrderAt sadece okunur (ödenmiş siparişlerden).</summary>
public sealed record AdminCustomer(Guid Id, string Name, string Phone, string? Address, string? Directions, string? Note,
    int OrderCount, decimal TotalSpent, DateTimeOffset? LastOrderAt,
    decimal AccountBalance = 0, decimal CreditLimit = 0, decimal LoyaltyPoints = 0, DateTimeOffset? ConsentAt = null);
/// <summary>ActiveFrom/ActiveTo doluysa saatli liste (happy hour); ActiveDays: bit 0 = Pazartesi, 0 = her gün.</summary>
public sealed record AdminPriceList(Guid Id, string Name, bool IsDefault, bool IsActive, TimeOnly? ActiveFrom = null, TimeOnly? ActiveTo = null, int ActiveDays = 0);
public sealed record AdminTerminal(Guid Id, string Name, TerminalTypeDto Type, Guid? ReceiptPrinterId, DateTimeOffset? LastSeenAt, bool IsActive, bool Approved = true);

/// <summary>Restoran ayarları. Anahtarlar: <see cref="SettingKeys"/>.</summary>
public sealed record SettingsDto(IReadOnlyDictionary<string, string> Values);

public static class SettingKeys
{
    public const string RestaurantName = "Restaurant.Name";
    public const string ReceiptHeader = "Receipt.Header";
    public const string ReceiptFooter = "Receipt.Footer";
    public const string ServiceChargePercent = "Pricing.ServiceChargePercent";
    public const string CoverChargePerGuest = "Pricing.CoverChargePerGuest";
    public const string BackupFolder = "Backup.Folder";
    public const string BackupTime = "Backup.Time";            // "03:00"
    public const string BackupKeepDays = "Backup.KeepDays";
    public const string PgDumpPath = "Backup.PgDumpPath";
    /// <summary>ESC/POS karakter tablosu numarası. Türkçe (PC857) çoğu yazıcıda 13'tür.</summary>
    public const string PrinterCodeTable = "Printing.CodeTable";
    /// <summary>Yeni sürümlerin arandığı adres (surum.json'un bulunduğu klasör/URL). Boşsa otomatik kontrol yapılmaz.</summary>
    public const string UpdateUrl = "Update.Url";
    /// <summary>Yedeğin ikinci kopyası (USB bellek, başka disk). Yedek parolası varsa şifreli kopyalanır. Boşsa kopyalanmaz.</summary>
    public const string BackupCopyFolder = "Backup.CopyFolder";
    /// <summary>"1": nakit ödeme alınınca fiş yazıcısına bağlı para çekmecesi açılır.</summary>
    public const string OpenDrawerOnCash = "Printing.OpenDrawerOnCash";
    /// <summary>Sadakat: harcamanın yüzde kaçı puan olarak kazanılır (0 = kapalı). 1 puan = 1 ₺.</summary>
    public const string LoyaltyPercent = "Loyalty.Percent";
    /// <summary>Santral / Caller ID cihazının arama bildirirken kullandığı gizli anahtar. Boşsa dışarıdan bildirim kabul edilmez.</summary>
    public const string CallerIdKey = "CallerId.Key";
    /// <summary>Personel primi: satışın yüzdesi (0 = prim hesaplanmaz).</summary>
    public const string StaffBonusPercent = "Staff.BonusPercent";
}

public static class Permissions
{
    public const string TakeOrder = "TakeOrder";
    public const string CancelSentItem = "CancelSentItem";
    public const string Complimentary = "Complimentary";
    public const string ApplyDiscount = "ApplyDiscount";
    public const string TakePayment = "TakePayment";
    public const string MoveTable = "MoveTable";
    public const string ReopenCheck = "ReopenCheck";
    public const string CashInOut = "CashInOut";
    public const string CloseBusinessDay = "CloseBusinessDay";
    public const string ViewReports = "ViewReports";
    public const string ManageMenu = "ManageMenu";
    public const string ManageUsers = "ManageUsers";
    public const string ManageSettings = "ManageSettings";
    public const string ManageStock = "ManageStock";
    public const string ManageCustomerAccounts = "ManageCustomerAccounts";
    public const string ManageReservations = "ManageReservations";

    public static readonly IReadOnlyDictionary<string, string> TurkishNames = new Dictionary<string, string>
    {
        [TakeOrder] = "Sipariş alma",
        [CancelSentItem] = "Gönderilmiş ürünü iptal",
        [Complimentary] = "İkram",
        [ApplyDiscount] = "İndirim",
        [TakePayment] = "Ödeme alma",
        [MoveTable] = "Masa taşıma / birleştirme",
        [ReopenCheck] = "Ödemeyi iptal / kapalı hesabı açma",
        [CashInOut] = "Kasa giriş / çıkış",
        [CloseBusinessDay] = "Gün sonu",
        [ViewReports] = "Raporlar",
        [ManageMenu] = "Menü yönetimi",
        [ManageUsers] = "Personel yönetimi",
        [ManageSettings] = "Ayarlar",
        [ManageStock] = "Stok yönetimi",
        [ManageCustomerAccounts] = "Veresiye ve tahsilat",
        [ManageReservations] = "Rezervasyon",
    };
}
