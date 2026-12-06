using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Tabloda düzenlenebilir satır: herhangi bir alan değişince "kaydedilmedi" olarak işaretlenir.</summary>
public abstract partial class EditableRow : ObservableObject
{
    [ObservableProperty] public partial bool IsDirty { get; set; }
    public Guid Id { get; set; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is not (nameof(IsDirty))) IsDirty = true;
    }

    public void MarkClean() => IsDirty = false;
}

public sealed partial class CategoryRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial Guid? ParentId { get; set; }
    [ObservableProperty] public partial string? Color { get; set; }
    [ObservableProperty] public partial int SortOrder { get; set; }
    [ObservableProperty] public partial Guid? StationId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;

    public static CategoryRow From(AdminCategory c)
    {
        var r = new CategoryRow { Id = c.Id, Name = c.Name, ParentId = c.ParentId, Color = c.Color, SortOrder = c.SortOrder, StationId = c.PreparationStationId, IsActive = c.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminCategory ToDto() => new(Id, ParentId, Name, Color, SortOrder, StationId, IsActive);
}

public sealed partial class AreaRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial int SortOrder { get; set; }
    [ObservableProperty] public partial Guid? PriceListId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;

    public static AreaRow From(AdminArea a)
    {
        var r = new AreaRow { Id = a.Id, Name = a.Name, SortOrder = a.SortOrder, PriceListId = a.PriceListId, IsActive = a.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminArea ToDto() => new(Id, Name, SortOrder, PriceListId, IsActive);
}

public sealed partial class TableRow : EditableRow
{
    [ObservableProperty] public partial Guid AreaId { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial int Capacity { get; set; } = 4;
    [ObservableProperty] public partial TableShapeDto Shape { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double Width { get; set; } = 100;
    public double Height { get; set; } = 100;

    public static TableRow From(AdminTable t)
    {
        var r = new TableRow { Id = t.Id, AreaId = t.AreaId, Name = t.Name, Capacity = t.Capacity, Shape = t.Shape, IsActive = t.IsActive, PosX = t.PosX, PosY = t.PosY, Width = t.Width, Height = t.Height };
        r.MarkClean();
        return r;
    }
    public AdminTable ToDto() => new(Id, AreaId, Name, Capacity, PosX, PosY, Width, Height, Shape, IsActive);
}

public sealed partial class PrinterRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial PrinterConnectionDto Connection { get; set; }
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial int Port { get; set; } = 9100;
    [ObservableProperty] public partial int PaperWidthMm { get; set; } = 80;
    [ObservableProperty] public partial Guid? FallbackPrinterId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;

    public static PrinterRow From(AdminPrinter p)
    {
        var r = new PrinterRow { Id = p.Id, Name = p.Name, Connection = p.Connection, Address = p.Address, Port = p.Port, PaperWidthMm = p.PaperWidthMm, FallbackPrinterId = p.FallbackPrinterId, IsActive = p.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminPrinter ToDto() => new(Id, Name, Connection, Address, Port, PaperWidthMm, FallbackPrinterId, IsActive);
}

public sealed partial class StationRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial Guid? PrinterId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    /// <summary>Fişler mutfak ekranında da görünür (yazıcı yoksa sadece ekranda).</summary>
    [ObservableProperty] public partial bool UsesKitchenDisplay { get; set; }

    public static StationRow From(AdminStation s)
    {
        var r = new StationRow { Id = s.Id, Name = s.Name, PrinterId = s.PrinterId, IsActive = s.IsActive, UsesKitchenDisplay = s.UsesKitchenDisplay };
        r.MarkClean();
        return r;
    }
    public AdminStation ToDto() => new(Id, Name, PrinterId, IsActive, UsesKitchenDisplay);
}

public sealed partial class TerminalRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial TerminalTypeDto Type { get; set; }
    [ObservableProperty] public partial Guid? ReceiptPrinterId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    public DateTimeOffset? LastSeenAt { get; set; }
    /// <summary>Yönetici onayı (1.4). Onaysız cihazdan giriş yapılamaz.</summary>
    public bool Approved { get; set; } = true;

    public static TerminalRow From(AdminTerminal t)
    {
        var r = new TerminalRow { Id = t.Id, Name = t.Name, Type = t.Type, ReceiptPrinterId = t.ReceiptPrinterId, IsActive = t.IsActive, LastSeenAt = t.LastSeenAt, Approved = t.Approved };
        r.MarkClean();
        return r;
    }
    public AdminTerminal ToDto() => new(Id, Name, Type, ReceiptPrinterId, LastSeenAt, IsActive, Approved);
}

public sealed partial class PaymentMethodRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial PaymentKindDto Kind { get; set; }
    [ObservableProperty] public partial int SortOrder { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;

    public static PaymentMethodRow From(AdminPaymentMethod m)
    {
        var r = new PaymentMethodRow { Id = m.Id, Name = m.Name, Kind = m.Kind, SortOrder = m.SortOrder, IsActive = m.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminPaymentMethod ToDto() => new(Id, Name, Kind, SortOrder, IsActive);
}

public sealed partial class PriceListRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool IsDefault { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    /// <summary>Saatli liste (happy hour): "17:00" - "19:00". İkisi de boşsa saatsiz liste.</summary>
    [ObservableProperty] public partial string StartText { get; set; } = "";
    [ObservableProperty] public partial string EndText { get; set; } = "";
    [ObservableProperty] public partial bool D0 { get; set; }
    [ObservableProperty] public partial bool D1 { get; set; }
    [ObservableProperty] public partial bool D2 { get; set; }
    [ObservableProperty] public partial bool D3 { get; set; }
    [ObservableProperty] public partial bool D4 { get; set; }
    [ObservableProperty] public partial bool D5 { get; set; }
    [ObservableProperty] public partial bool D6 { get; set; }

    public string ScheduleText => TryTime(StartText, out var f) && TryTime(EndText, out var t) && f is { } ff && t is { } tt
        ? PriceSchedule.Describe(ff, tt, Days) : "";

    private int Days => (D0 ? 1 : 0) | (D1 ? 2 : 0) | (D2 ? 4 : 0) | (D3 ? 8 : 0) | (D4 ? 16 : 0) | (D5 ? 32 : 0) | (D6 ? 64 : 0);

    private static bool TryTime(string s, out TimeOnly? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(s)) return true;
        var text = s.Trim().Replace('.', ':');
        if (text.Length <= 2 && int.TryParse(text, out var h) && h is >= 0 and < 24) { value = new TimeOnly(h, 0); return true; }
        if (TimeOnly.TryParseExact(text, ["H:mm", "HH:mm"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t)) { value = t; return true; }
        return false;
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(StartText) or nameof(EndText) or [ 'D', _ ]) base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(ScheduleText)));
    }

    public static PriceListRow From(AdminPriceList p)
    {
        var r = new PriceListRow
        {
            Id = p.Id, Name = p.Name, IsDefault = p.IsDefault, IsActive = p.IsActive,
            StartText = p.ActiveFrom?.ToString("HH:mm") ?? "", EndText = p.ActiveTo?.ToString("HH:mm") ?? "",
            D0 = (p.ActiveDays & 1) != 0, D1 = (p.ActiveDays & 2) != 0, D2 = (p.ActiveDays & 4) != 0, D3 = (p.ActiveDays & 8) != 0,
            D4 = (p.ActiveDays & 16) != 0, D5 = (p.ActiveDays & 32) != 0, D6 = (p.ActiveDays & 64) != 0,
        };
        r.MarkClean();
        return r;
    }

    public AdminPriceList ToDto()
    {
        if (!TryTime(StartText, out var f) || !TryTime(EndText, out var t))
            throw new Services.ApiException($"\"{Name}\": saat SS:dd biçiminde yazılmalı (örn. 17:00).", System.Net.HttpStatusCode.BadRequest);
        if ((f is null) != (t is null))
            throw new Services.ApiException($"\"{Name}\": saatli liste için başlangıç ve bitiş saatinin ikisi de yazılmalı.", System.Net.HttpStatusCode.BadRequest);
        return new(Id, Name, IsDefault, IsActive, f, t, f is null ? 0 : Days);
    }
}

public sealed partial class UserRow : EditableRow
{
    [ObservableProperty] public partial string FullName { get; set; } = "";
    [ObservableProperty] public partial string Username { get; set; } = "";
    [ObservableProperty] public partial Guid RoleId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string NewPin { get; set; } = "";

    public static UserRow From(AdminUser u)
    {
        var r = new UserRow { Id = u.Id, FullName = u.FullName, Username = u.Username, RoleId = u.RoleId, IsActive = u.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminUser ToDto() => new(Id, FullName, Username, RoleId, IsActive, string.IsNullOrEmpty(NewPin) ? null : NewPin, null);
}

public sealed partial class RoleRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    public ObservableCollection<PermissionOption> Permissions { get; } = [];

    public static RoleRow From(AdminRole role)
    {
        var r = new RoleRow { Id = role.Id, Name = role.Name };
        foreach (var (key, name) in Contracts.Permissions.TurkishNames)
        {
            var option = new PermissionOption(key, name) { IsChecked = role.Permissions.Contains(key) };
            option.PropertyChanged += (_, _) => r.IsDirty = true;
            r.Permissions.Add(option);
        }
        r.MarkClean();
        return r;
    }
    public AdminRole ToDto() => new(Id, Name, Permissions.Where(p => p.IsChecked).Select(p => p.Key).ToList());
}

public sealed partial class PermissionOption(string key, string name) : ObservableObject
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    [ObservableProperty] public partial bool IsChecked { get; set; }
}

public sealed partial class ModifierRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial decimal PriceDelta { get; set; }
    [ObservableProperty] public partial int SortOrder { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    /// <summary>Menü paketi seçimi: bu seçenek bu ürün olarak hazırlanır (kendi yerine gider, kendi reçetesi düşer).</summary>
    [ObservableProperty] public partial Guid? LinkedProductId { get; set; }
    /// <summary>Ekstra / çıkarılan malzeme: stok kalemi ve temel birimde miktar (+30 gr, -20 gr).</summary>
    [ObservableProperty] public partial Guid? StockItemId { get; set; }
    [ObservableProperty] public partial decimal StockQuantityDelta { get; set; }
}

public sealed partial class ModifierGroupRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial int MinSelect { get; set; }
    [ObservableProperty] public partial int MaxSelect { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    public ObservableCollection<ModifierRow> Modifiers { get; } = [];

    public static ModifierGroupRow From(AdminModifierGroup g)
    {
        var r = new ModifierGroupRow { Id = g.Id, Name = g.Name, MinSelect = g.MinSelect, MaxSelect = g.MaxSelect, IsActive = g.IsActive };
        foreach (var m in g.Modifiers)
        {
            var mr = new ModifierRow
            {
                Id = m.Id, Name = m.Name, PriceDelta = m.PriceDelta, SortOrder = m.SortOrder, IsActive = m.IsActive,
                LinkedProductId = m.LinkedProductId, StockItemId = m.StockItemId, StockQuantityDelta = m.StockQuantityDelta,
            };
            mr.MarkClean();
            r.Modifiers.Add(mr);
        }
        r.MarkClean();
        return r;
    }
    public AdminModifierGroup ToDto() => new(Id, Name, MinSelect, MaxSelect, IsActive,
        Modifiers.Select((m, i) => new AdminModifier(m.Id, m.Name, m.PriceDelta, m.SortOrder == 0 ? i : m.SortOrder, m.IsActive,
            m.LinkedProductId, m.StockItemId, m.StockItemId is null ? 0 : m.StockQuantityDelta)).ToList());
}

/// <summary>Porsiyon satırı. Fiyatlar tüm listeler için tutulur; tabloda seçili listenin fiyatı düzenlenir.</summary>
public sealed partial class PortionRow : EditableRow
{
    private Guid _priceListId;
    public Dictionary<Guid, decimal> Prices { get; } = [];

    [ObservableProperty] public partial string Name { get; set; } = "Normal";
    [ObservableProperty] public partial decimal RecipeMultiplier { get; set; } = 1;

    /// <summary>Seçili fiyat listesindeki fiyat (boş = bu listede fiyat yok, varsayılan fiyat kullanılır).</summary>
    public decimal? Price
    {
        get => Prices.TryGetValue(_priceListId, out var p) ? p : null;
        set
        {
            if (value is { } v) Prices[_priceListId] = v;
            else Prices.Remove(_priceListId);
            OnPropertyChanged();
        }
    }

    public void ShowPriceList(Guid priceListId)
    {
        var dirty = IsDirty;
        _priceListId = priceListId;
        OnPropertyChanged(nameof(Price));
        IsDirty = dirty;
    }
}

public sealed partial class ProductEditor : ObservableObject
{
    public Guid Id { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial Guid CategoryId { get; set; }
    [ObservableProperty] public partial string? Description { get; set; }
    [ObservableProperty] public partial Guid? StationId { get; set; }
    [ObservableProperty] public partial decimal VatRate { get; set; } = 10;
    [ObservableProperty] public partial bool IsSoldOut { get; set; }
    [ObservableProperty] public partial int SortOrder { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    public ObservableCollection<PortionRow> Portions { get; } = [];
    public ObservableCollection<PermissionOption> ModifierGroups { get; } = [];
    /// <summary>Menü paketi içeriği; boşsa normal ürün.</summary>
    public ObservableCollection<ComboComponentRow> ComboComponents { get; } = [];
    /// <summary>Başka bir paketin içinde kullanılıyorsa bu ürün paket yapılamaz (bölüm gizlenir).</summary>
    public bool CanBeCombo { get; init; } = true;

    public AdminProduct ToDto() => new(Id, CategoryId, Name, Description, null, StationId, VatRate, IsSoldOut, SortOrder, IsActive,
        Portions.Select((p, i) => new AdminPortion(p.Id, p.Name, p.RecipeMultiplier, i, new Dictionary<Guid, decimal>(p.Prices))).ToList(),
        ModifierGroups.Where(g => g.IsChecked).Select(g => Guid.Parse(g.Key)).ToList(),
        ComboComponents.Where(c => c.ProductId is not null && c.PortionId is not null)
            .Select(c => new AdminComboComponent(c.ProductId!.Value, c.PortionId!.Value, c.Quantity)).ToList());
}

/// <summary>Menü paketi içeriği satırı: ürün seçilince porsiyon listesi o ürünün porsiyonları olur.</summary>
public sealed partial class ComboComponentRow(Func<Guid, IReadOnlyList<Option<Guid>>> portionsOf) : ObservableObject
{
    [ObservableProperty] public partial Guid? ProductId { get; set; }
    [ObservableProperty] public partial Guid? PortionId { get; set; }
    [ObservableProperty] public partial decimal Quantity { get; set; } = 1;
    public IReadOnlyList<Option<Guid>> PortionOptions => ProductId is { } id ? portionsOf(id) : [];

    partial void OnProductIdChanged(Guid? value)
    {
        OnPropertyChanged(nameof(PortionOptions));
        if (PortionOptions.All(o => o.Value != PortionId)) PortionId = PortionOptions.FirstOrDefault()?.Value;
    }
}

public sealed record FailedTicket(Guid Id, string Station, int CheckNo, DateTimeOffset CreatedAt, string? Error);
// Yedek durumu: Hanci.Contracts.BackupStatusDto
public sealed record BackupResultDto(string File, long SizeBytes, DateTimeOffset At);

/// <summary>Ayar satırı (anahtar → Türkçe etiket).</summary>
public sealed partial class SettingRow(string key, string label, string value, string? hint = null) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public string? Hint { get; } = hint;
    [ObservableProperty] public partial string Value { get; set; } = value;
}

public sealed record Option<T>(T Value, string Text);

public sealed partial class CustomerRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Phone { get; set; } = "";
    [ObservableProperty] public partial string? Address { get; set; }
    [ObservableProperty] public partial string? Directions { get; set; }
    [ObservableProperty] public partial string? Note { get; set; }
    /// <summary>KVKK: kişisel verilerin işlenmesine onay alındı.</summary>
    [ObservableProperty] public partial bool HasConsent { get; set; }
    public int OrderCount { get; init; }
    public decimal TotalSpent { get; init; }
    public DateTimeOffset? LastOrderAt { get; init; }
    public decimal AccountBalance { get; set; }
    public decimal CreditLimit { get; set; }
    public decimal LoyaltyPoints { get; set; }

    public static CustomerRow From(AdminCustomer c)
    {
        var r = new CustomerRow
        {
            Id = c.Id, Name = c.Name, Phone = c.Phone.Length == 10 ? "0" + c.Phone : c.Phone,
            Address = c.Address, Directions = c.Directions, Note = c.Note,
            OrderCount = c.OrderCount, TotalSpent = c.TotalSpent, LastOrderAt = c.LastOrderAt,
            AccountBalance = c.AccountBalance, CreditLimit = c.CreditLimit, LoyaltyPoints = c.LoyaltyPoints, HasConsent = c.ConsentAt is not null,
        };
        r.MarkClean();
        return r;
    }
    public AdminCustomer ToDto() => new(Id, Name, Phone, Address, Directions, Note, 0, 0, null,
        ConsentAt: HasConsent ? DateTimeOffset.UtcNow : null);
}
