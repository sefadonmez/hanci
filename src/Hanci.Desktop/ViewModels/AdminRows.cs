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

    public static StationRow From(AdminStation s)
    {
        var r = new StationRow { Id = s.Id, Name = s.Name, PrinterId = s.PrinterId, IsActive = s.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminStation ToDto() => new(Id, Name, PrinterId, IsActive);
}

public sealed partial class TerminalRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial TerminalTypeDto Type { get; set; }
    [ObservableProperty] public partial Guid? ReceiptPrinterId { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    public DateTimeOffset? LastSeenAt { get; set; }

    public static TerminalRow From(AdminTerminal t)
    {
        var r = new TerminalRow { Id = t.Id, Name = t.Name, Type = t.Type, ReceiptPrinterId = t.ReceiptPrinterId, IsActive = t.IsActive, LastSeenAt = t.LastSeenAt };
        r.MarkClean();
        return r;
    }
    public AdminTerminal ToDto() => new(Id, Name, Type, ReceiptPrinterId, LastSeenAt, IsActive);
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

    public static PriceListRow From(AdminPriceList p)
    {
        var r = new PriceListRow { Id = p.Id, Name = p.Name, IsDefault = p.IsDefault, IsActive = p.IsActive };
        r.MarkClean();
        return r;
    }
    public AdminPriceList ToDto() => new(Id, Name, IsDefault, IsActive);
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
            var mr = new ModifierRow { Id = m.Id, Name = m.Name, PriceDelta = m.PriceDelta, SortOrder = m.SortOrder, IsActive = m.IsActive };
            mr.MarkClean();
            r.Modifiers.Add(mr);
        }
        r.MarkClean();
        return r;
    }
    public AdminModifierGroup ToDto() => new(Id, Name, MinSelect, MaxSelect, IsActive,
        Modifiers.Select((m, i) => new AdminModifier(m.Id, m.Name, m.PriceDelta, m.SortOrder == 0 ? i : m.SortOrder, m.IsActive)).ToList());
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

    public AdminProduct ToDto() => new(Id, CategoryId, Name, Description, null, StationId, VatRate, IsSoldOut, SortOrder, IsActive,
        Portions.Select((p, i) => new AdminPortion(p.Id, p.Name, p.RecipeMultiplier, i, new Dictionary<Guid, decimal>(p.Prices))).ToList(),
        ModifierGroups.Where(g => g.IsChecked).Select(g => Guid.Parse(g.Key)).ToList());
}

public sealed record FailedTicket(Guid Id, string Station, int CheckNo, DateTimeOffset CreatedAt, string? Error);
public sealed record BackupInfo(BackupResultDto? LastBackup, string? LastError);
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
    public int OrderCount { get; init; }
    public decimal TotalSpent { get; init; }
    public DateTimeOffset? LastOrderAt { get; init; }

    public static CustomerRow From(AdminCustomer c)
    {
        var r = new CustomerRow
        {
            Id = c.Id, Name = c.Name, Phone = c.Phone.Length == 10 ? "0" + c.Phone : c.Phone,
            Address = c.Address, Directions = c.Directions, Note = c.Note,
            OrderCount = c.OrderCount, TotalSpent = c.TotalSpent, LastOrderAt = c.LastOrderAt,
        };
        r.MarkClean();
        return r;
    }
    public AdminCustomer ToDto() => new(Id, Name, Phone, Address, Directions, Note, 0, 0, null);
}
