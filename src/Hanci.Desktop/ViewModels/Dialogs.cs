using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Enter tuşuyla onaylanabilen ekran veya pencere.</summary>
public interface ISubmitTarget
{
    void Submit();
}

/// <summary>Fiziksel klavyeden rakam, virgül, silme ve Enter alabilen ekran veya pencere (PIN, tutar).</summary>
public interface IKeypadTarget : ISubmitTarget
{
    void TypeKey(string key);
    void EraseKey();
}

/// <summary>Ekranın üstünde açılan, sonucu beklenebilen pencere.</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<object?> _tcs = new();
    public Task<object?> Result => _tcs.Task;
    public string Title { get; protected init; } = "";

    protected void Close(object? result) => _tcs.TrySetResult(result);

    [RelayCommand]
    protected virtual void Cancel() => Close(null);
}

public sealed partial class MessageDialogViewModel : DialogViewModel, ISubmitTarget
{
    public void Submit() => Ok();

    public MessageDialogViewModel(string title, string message, bool isConfirm)
    {
        Title = title;
        Message = message;
        IsConfirm = isConfirm;
    }

    public string Message { get; }
    public bool IsConfirm { get; }

    [RelayCommand] private void Ok() => Close(IsConfirm ? true : new object());
    protected override void Cancel() => Close(IsConfirm ? false : new object());
}

/// <summary>Sayı tuş takımı ortak mantığı (PIN ve tutar girişi).</summary>
public abstract partial class KeypadDialogViewModel : DialogViewModel, IKeypadTarget
{
    public void TypeKey(string key) => Key(key);
    public void EraseKey() => Backspace();
    public abstract void Submit();

    [ObservableProperty] public partial string Input { get; set; } = "";
    protected virtual int MaxLength => 10;
    protected virtual bool AllowDecimal => false;

    [RelayCommand]
    private void Key(string key)
    {
        if (key == "," && (!AllowDecimal || Input.Contains(','))) return;
        if (key == "," && Input.Length == 0) Input = "0";
        if (Input.Length >= MaxLength) return;
        if (Input.Contains(',') && Input.Split(',')[1].Length >= 2) return; // kuruş: 2 hane
        Input = Input == "0" && key != "," ? key : Input + key;
    }

    [RelayCommand] private void Backspace() => Input = Input.Length > 0 ? Input[..^1] : "";
    [RelayCommand] private void Clear() => Input = "";
}

public sealed partial class PinDialogViewModel : KeypadDialogViewModel
{
    public PinDialogViewModel(string title, string prompt)
    {
        Title = title;
        Prompt = prompt;
    }

    public string Prompt { get; }
    protected override int MaxLength => 6;
    public string Masked => new('●', Input.Length);
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Input)) base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Masked)));
    }

    public override void Submit() => Ok();
    [RelayCommand] private void Ok() { if (Input.Length >= 4) Close(Input); }
}

public sealed partial class NumberDialogViewModel : KeypadDialogViewModel
{
    private readonly bool _allowDecimal;

    public NumberDialogViewModel(string title, string prompt, decimal? initial, bool allowDecimal, IEnumerable<decimal>? quickValues = null)
    {
        Title = title;
        Prompt = prompt;
        _allowDecimal = allowDecimal;
        if (initial is { } v && v != 0) Input = v.ToString(allowDecimal ? "0.##" : "0", CultureInfo.GetCultureInfo("tr-TR"));
        QuickValues = [.. quickValues ?? []];
    }

    public string Prompt { get; }
    public List<decimal> QuickValues { get; }
    protected override bool AllowDecimal => _allowDecimal;

    [RelayCommand] private void Quick(decimal value) => Close(value);
    public override void Submit() => Ok();

    [RelayCommand]
    private void Ok()
    {
        if (decimal.TryParse(Input, NumberStyles.Number, CultureInfo.GetCultureInfo("tr-TR"), out var value)) Close(value);
    }
}

/// <summary>Serbest metin (sebep, not). Hazır seçeneklerle tek dokunuşta seçilebilir.</summary>
public sealed partial class TextDialogViewModel : DialogViewModel, ISubmitTarget
{
    public void Submit() => Ok();

    public TextDialogViewModel(string title, string prompt, IEnumerable<string>? options = null, string? initial = null, bool required = true)
    {
        Title = title;
        Prompt = prompt;
        Options = [.. options ?? []];
        Text = initial ?? "";
        Required = required;
    }

    public string Prompt { get; }
    public List<string> Options { get; }
    public bool Required { get; }
    [ObservableProperty] public partial string Text { get; set; }

    [RelayCommand] private void Pick(string option) => Close(option);

    [RelayCommand]
    private void Ok()
    {
        if (!Required || !string.IsNullOrWhiteSpace(Text)) Close(Text.Trim());
    }
}

/// <summary>Seçeneklerden birini seçtirir (örn. masa, kişi, ödeme tipi).</summary>
public sealed partial class ChoiceDialogViewModel : DialogViewModel
{
    public ChoiceDialogViewModel(string title, IEnumerable<Choice> choices)
    {
        Title = title;
        Choices = [.. choices];
    }

    public List<Choice> Choices { get; }
    [RelayCommand] private void Pick(Choice choice) => Close(choice.Value);
}

public sealed record Choice(string Text, object Value, string? Detail = null, string? Group = null);

// ── Ürün seçenekleri (porsiyon, ekstra, not, adet) ────────────────

public sealed partial class ProductOptionsDialogViewModel : DialogViewModel
{
    private readonly ProductDto _product;

    public ProductOptionsDialogViewModel(ProductDto product, IEnumerable<ModifierGroupDto> groups, Guid priceListId, Guid defaultPriceListId)
    {
        _product = product;
        Title = product.Name;
        Portions = product.Portions.Select(p => new PortionOption(p,
            p.Prices.TryGetValue(priceListId, out var price) ? price : p.Prices.GetValueOrDefault(defaultPriceListId))).ToList();
        SelectedPortion = Portions.FirstOrDefault();
        Groups = groups.Select(g => new ModifierGroupOption(g, this)).ToList();
    }

    public List<PortionOption> Portions { get; }
    public List<ModifierGroupOption> Groups { get; }
    public bool HasManyPortions => Portions.Count > 1;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineTotal))] public partial PortionOption? SelectedPortion { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(LineTotal))] public partial decimal Quantity { get; set; } = 1;
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    public decimal LineTotal => ((SelectedPortion?.Price ?? 0) + Groups.SelectMany(g => g.Options).Where(o => o.IsSelected).Sum(o => o.Modifier.PriceDelta)) * Quantity;
    internal void Refresh() => OnPropertyChanged(nameof(LineTotal));

    [RelayCommand] private void SelectPortion(PortionOption p) => SelectedPortion = p;

    partial void OnSelectedPortionChanged(PortionOption? value)
    {
        foreach (var p in Portions) p.IsSelected = p == value;
    }
    [RelayCommand] private void Plus() => Quantity++;
    [RelayCommand] private void Minus() { if (Quantity > 1) Quantity--; }

    [RelayCommand]
    private void Ok()
    {
        if (SelectedPortion is null) { Error = "Porsiyon seçin."; return; }
        foreach (var g in Groups)
        {
            var count = g.Options.Count(o => o.IsSelected);
            if (count < g.Group.MinSelect) { Error = $"\"{g.Group.Name}\" için seçim yapın."; return; }
        }
        Close(new NewItem(_product.Id, SelectedPortion.Portion.Id, Quantity,
            Groups.SelectMany(g => g.Options).Where(o => o.IsSelected).Select(o => o.Modifier.Id).ToList(),
            string.IsNullOrWhiteSpace(Note) ? null : Note.Trim()));
    }
}

public sealed partial class PortionOption(PortionDto portion, decimal price) : ObservableObject
{
    public PortionDto Portion { get; } = portion;
    public decimal Price { get; } = price;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed class ModifierGroupOption
{
    public ModifierGroupOption(ModifierGroupDto group, ProductOptionsDialogViewModel owner)
    {
        Group = group;
        Options = group.Modifiers.Select(m => new ModifierOption(m, this, owner)).ToList();
    }

    public ModifierGroupDto Group { get; }
    public List<ModifierOption> Options { get; }
    public string Hint => Group.MaxSelect == 1 ? "(birini seçin)" : Group.MinSelect > 0 ? $"(en az {Group.MinSelect})" : "";
}

public sealed partial class ModifierOption(ModifierDto modifier, ModifierGroupOption group, ProductOptionsDialogViewModel owner) : ObservableObject
{
    public ModifierDto Modifier { get; } = modifier;
    public string PriceText => Modifier.PriceDelta == 0 ? "" : $"+{Modifier.PriceDelta:N2} ₺";

    [ObservableProperty] public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value)
    {
        // Tek seçimli grupta diğerlerini kaldır; en fazla sınırını aşma
        if (value && group.Group.MaxSelect == 1)
            foreach (var other in group.Options.Where(o => o != this)) other.IsSelected = false;
        else if (value && group.Group.MaxSelect > 1 && group.Options.Count(o => o.IsSelected) > group.Group.MaxSelect)
            IsSelected = false;
        owner.Refresh();
    }

    [RelayCommand] private void Toggle() => IsSelected = !IsSelected;
}

// ── Adisyon kalemlerinden seçim (iptal, ikram, aktarma, ürün bazlı ödeme) ──

public sealed partial class ItemSelectDialogViewModel : DialogViewModel
{
    public ItemSelectDialogViewModel(string title, string actionText, IEnumerable<SelectableItem> items, bool needsReason, IEnumerable<string>? reasons = null)
    {
        Title = title;
        ActionText = actionText;
        Items = [.. items];
        NeedsReason = needsReason;
        Reasons = [.. reasons ?? []];
    }

    public ObservableCollection<SelectableItem> Items { get; }
    public string ActionText { get; }
    public bool NeedsReason { get; }
    public List<string> Reasons { get; }
    [ObservableProperty] public partial string Reason { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    [RelayCommand] private void PickReason(string r) => Reason = r;
    [RelayCommand] private void SelectAll() { foreach (var i in Items) i.Selected = i.Max; }

    [RelayCommand]
    private void Ok()
    {
        var selected = Items.Where(i => i.Selected > 0).Select(i => new ItemQuantity(i.Id, i.Selected)).ToList();
        if (selected.Count == 0) { Error = "En az bir ürün seçin."; return; }
        if (NeedsReason && string.IsNullOrWhiteSpace(Reason)) { Error = "Sebep yazın veya seçin."; return; }
        Close(new ItemSelection(selected, Reason.Trim()));
    }
}

public sealed record ItemSelection(List<ItemQuantity> Items, string Reason);

public sealed partial class SelectableItem(Guid id, string name, decimal max, decimal unitAmount) : ObservableObject
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    public decimal Max { get; } = max;
    public decimal UnitAmount { get; } = unitAmount;

    [ObservableProperty] public partial decimal Selected { get; set; }

    [RelayCommand] private void Plus() => Selected = Math.Min(Max, Selected + (Max - Selected >= 1 ? 1 : Max - Selected));
    [RelayCommand] private void Minus() => Selected = Math.Max(0, Selected - 1);
    [RelayCommand] private void Toggle() => Selected = Selected > 0 ? 0 : Max;
}
