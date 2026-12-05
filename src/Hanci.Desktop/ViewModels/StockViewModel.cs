using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Sayı girişi: "2,5" ve "2.5" ikisi de 2,5 okunur (Türkçe klavyede nokta binlik ayracı sanılmasın).</summary>
internal static class Num
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static bool TryParse(string? text, out decimal value)
    {
        value = 0;
        var t = (text ?? "").Replace("₺", "").Replace(" ", "").Trim();
        if (t.Length == 0) return false;
        if (t.Contains('.') && !t.Contains(',')) t = t.Replace('.', ',');
        return decimal.TryParse(t, NumberStyles.Number, Tr, out value);
    }

    public static string Format(decimal value) => value.ToString("0.###", Tr);
}

/// <summary>Stok kalemi satırı. Miktarlar temel birimde (gr/ml/adet) tutulur; ekranda kg/lt/adet gösterilir.</summary>
public sealed partial class StockItemRow : EditableRow
{
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial StockUnitDto Unit { get; set; }
    [ObservableProperty] public partial bool IsSemiFinished { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial decimal CriticalQuantity { get; set; }
    [ObservableProperty] public partial decimal RecipeYield { get; set; } = 1;
    public decimal Quantity { get; private set; }
    public decimal AverageUnitCost { get; private set; }
    public int RecipeLineCount { get; private set; }

    private decimal Factor => StockUnits.DisplayFactor(Unit);
    public string UnitName => StockUnits.DisplayName(Unit);
    public string BaseUnitName => StockUnits.BaseName(Unit);

    /// <summary>Kritik seviye ekran biriminde (kg / lt / adet).</summary>
    public decimal CriticalDisplay
    {
        get => CriticalQuantity / Factor;
        set { CriticalQuantity = value * Factor; OnPropertyChanged(); }
    }
    /// <summary>Ara ürün tarifinin verimi ekran biriminde.</summary>
    public decimal YieldDisplay
    {
        get => RecipeYield / Factor;
        set { RecipeYield = value * Factor; OnPropertyChanged(); }
    }

    public string QuantityText => StockUnits.Format(Quantity, Unit);
    public string CriticalText => CriticalQuantity > 0 ? StockUnits.Format(CriticalQuantity, Unit) : "";
    public string CostText => AverageUnitCost > 0 ? $"{AverageUnitCost * Factor:N2} ₺/{UnitName}" : "—";
    public decimal Value => Quantity > 0 ? Quantity * AverageUnitCost : 0;
    public bool IsCritical => IsActive && CriticalQuantity > 0 && Quantity <= CriticalQuantity;
    public bool IsNegative => Quantity < 0;
    public string Kind => IsSemiFinished ? "Ara ürün" : "Hammadde";

    partial void OnUnitChanged(StockUnitDto value)
    {
        OnPropertyChanged(nameof(CriticalDisplay));
        OnPropertyChanged(nameof(YieldDisplay));
        OnPropertyChanged(nameof(UnitName));
    }

    public static StockItemRow From(StockItemDto d)
    {
        var r = new StockItemRow
        {
            Id = d.Id, Name = d.Name, Unit = d.Unit, IsSemiFinished = d.IsSemiFinished, IsActive = d.IsActive,
            CriticalQuantity = d.CriticalQuantity, RecipeYield = d.RecipeYield,
            Quantity = d.Quantity, AverageUnitCost = d.AverageUnitCost, RecipeLineCount = d.RecipeLineCount,
        };
        r.MarkClean();
        return r;
    }

    public SaveStockItemRequest ToDto() => new(Id, Name, Unit, IsSemiFinished, CriticalQuantity, RecipeYield <= 0 ? 1 : RecipeYield, IsActive);
}

/// <summary>Reçete satırı: malzeme, net miktar (temel birim), fire yüzdesi; maliyet anlık hesaplanır.</summary>
public sealed partial class RecipeLineRow(Func<Guid, StockItemRow?> itemOf) : ObservableObject
{
    [ObservableProperty] public partial Guid? StockItemId { get; set; }
    [ObservableProperty] public partial decimal Quantity { get; set; }
    [ObservableProperty] public partial decimal WastePercent { get; set; }

    private StockItemRow? Item => StockItemId is { } id ? itemOf(id) : null;
    public string UnitText => Item?.BaseUnitName ?? "";
    public decimal Gross => WastePercent is > 0 and < 100 ? Quantity / (1 - WastePercent / 100) : Quantity;
    public decimal Cost => Item is { } i ? Gross * i.AverageUnitCost : 0;
    public string CostText => Item is { AverageUnitCost: > 0 } ? $"{Cost:N2} ₺" : "maliyet yok";

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(StockItemId) or nameof(Quantity) or nameof(WastePercent))
        {
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(UnitText)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(CostText)));
            base.OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Cost)));
        }
    }
}

/// <summary>Reçeteler sekmesindeki ürün: porsiyon maliyetleri ve kâr yüzdesi.</summary>
public sealed record ProductCostRow(ProductCostDto Dto)
{
    public string Name => Dto.ProductName;
    public string Category => Dto.CategoryName;
    private PortionCostDto? Main => Dto.Portions.FirstOrDefault();
    public string CostText => Dto.HasRecipe || Dto.IsCombo ? $"{Main?.Cost ?? 0:N2} ₺" : "reçete yok";
    public string MarginText => (Dto.HasRecipe || Dto.IsCombo) && Main?.MarginPercent is { } m ? $"%{m:0}" : "";
    public bool LowMargin => (Dto.HasRecipe || Dto.IsCombo) && Main?.MarginPercent is < 60;
    public string PortionsText => string.Join("\n", Dto.Portions.Select(p =>
        $"{p.Name}: maliyet {p.Cost:N2} ₺" + (p.Price is { } pr ? $"  ·  fiyat {pr:N2} ₺" : "  ·  fiyat yok")
        + (p.MarginPercent is { } m ? $"  ·  kâr %{m:0} (KDV hariç)" : "")));
}

public sealed record MovementRow(StockMovementDto Dto)
{
    public static string TypeName(StockMovementTypeDto t) => t switch
    {
        StockMovementTypeDto.Purchase => "Alış",
        StockMovementTypeDto.Sale => "Satış",
        StockMovementTypeDto.Waste => "Fire / zayi",
        StockMovementTypeDto.Production => "Üretim",
        StockMovementTypeDto.CountAdjustment => "Sayım farkı",
        _ => "Satış iadesi",
    };
    public string TypeText => TypeName(Dto.Type);
    public string QuantityText => (Dto.Quantity > 0 ? "+" : "") + StockUnits.Format(Dto.Quantity, Dto.Unit);
    public string CostText => Dto.UnitCost > 0 ? $"{Dto.UnitCost * StockUnits.DisplayFactor(Dto.Unit):N2} ₺/{StockUnits.DisplayName(Dto.Unit)}" : "";
    public decimal Value => Dto.Quantity * Dto.UnitCost;
    public bool IsOut => Dto.Quantity < 0;
}

/// <summary>Stok ve maliyet sayfası: durum, kalemler, reçeteler, hareketler, kâr raporu.</summary>
public sealed partial class StockViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public const int TabStatus = 0, TabItems = 1, TabRecipes = 2, TabMovements = 3, TabProfit = 4;
    public override string Title => "Stok ve Maliyet";

    [ObservableProperty] public partial int SelectedTab { get; set; }

    public List<Option<StockUnitDto>> UnitOptions { get; } =
        [new(StockUnitDto.Gram, "Gram (kg)"), new(StockUnitDto.Milliliter, "Mililitre (lt)"), new(StockUnitDto.Piece, "Adet")];

    // ── Durum ve kalemler ──
    public ObservableCollection<StockItemRow> Items { get; } = [];
    [ObservableProperty] public partial bool OnlyCritical { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    public IEnumerable<StockItemRow> StatusItems => Items.Where(i => i.Id != Guid.Empty && (!OnlyCritical || i.IsCritical || i.IsNegative)
        && (Search.Length == 0 || i.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase)));
    public string StatusSummary
    {
        get
        {
            var saved = Items.Where(i => i.Id != Guid.Empty).ToList();
            var critical = saved.Count(i => i.IsCritical);
            var negative = saved.Count(i => i.IsNegative);
            return $"{saved.Count} kalem  ·  stok değeri {saved.Sum(i => i.Value):N2} ₺"
                   + (critical > 0 ? $"  ·  {critical} kalem kritik seviyede" : "")
                   + (negative > 0 ? $"  ·  {negative} kalem eksiye düşmüş (sayım gerekli)" : "");
        }
    }

    partial void OnOnlyCriticalChanged(bool value) => OnPropertyChanged(nameof(StatusItems));
    partial void OnSearchChanged(string value) => OnPropertyChanged(nameof(StatusItems));

    // ── Reçeteler ──
    public ObservableCollection<ProductCostRow> Costs { get; } = [];
    [ObservableProperty] public partial bool RecipeForSemi { get; set; }
    [ObservableProperty] public partial string RecipeSearch { get; set; } = "";
    [ObservableProperty] public partial ProductCostRow? SelectedCost { get; set; }
    [ObservableProperty] public partial StockItemRow? SelectedSemi { get; set; }
    public ObservableCollection<RecipeLineRow> RecipeLines { get; } = [];
    public ObservableCollection<Option<Guid?>> RecipeItemOptions { get; } = [];
    [ObservableProperty] public partial string? RecipeTitle { get; set; }
    [ObservableProperty] public partial string? RecipeHint { get; set; }
    public bool HasRecipeTarget => RecipeTitle is not null;
    public string RecipeTotalText => $"Reçete maliyeti: {RecipeLines.Sum(l => l.Cost):N2} ₺"
        + (RecipeForSemi && SelectedSemi is { } s ? $"  ·  {StockUnits.Format(s.RecipeYield, s.Unit)} için" : "  ·  1 \"Normal\" porsiyon için");
    public IEnumerable<ProductCostRow> FilteredCosts => Costs.Where(c => RecipeSearch.Length == 0
        || c.Name.Contains(RecipeSearch, StringComparison.CurrentCultureIgnoreCase) || c.Category.Contains(RecipeSearch, StringComparison.CurrentCultureIgnoreCase));
    public IEnumerable<StockItemRow> SemiItems => Items.Where(i => i.IsSemiFinished && i.Id != Guid.Empty);

    partial void OnRecipeSearchChanged(string value) => OnPropertyChanged(nameof(FilteredCosts));
    partial void OnRecipeForSemiChanged(bool value) { RecipeTitle = null; RecipeLines.Clear(); SelectedCost = null; SelectedSemi = null; OnPropertyChanged(nameof(HasRecipeTarget)); }
    partial void OnSelectedCostChanged(ProductCostRow? value) { if (value is not null && !_suppressRecipeLoad) _ = Shell.RunAsync(() => LoadProductRecipeAsync(value)); }
    partial void OnSelectedSemiChanged(StockItemRow? value) { if (value is not null) _ = Shell.RunAsync(() => LoadSemiRecipeAsync(value)); }
    partial void OnRecipeTitleChanged(string? value) => OnPropertyChanged(nameof(HasRecipeTarget));

    // ── Hareketler ──
    public ObservableCollection<MovementRow> Movements { get; } = [];
    [ObservableProperty] public partial DateTime MoveFrom { get; set; } = DateTime.Today.AddDays(-6);
    [ObservableProperty] public partial DateTime MoveTo { get; set; } = DateTime.Today;
    [ObservableProperty] public partial StockMovementTypeDto? MoveType { get; set; }
    [ObservableProperty] public partial Guid? MoveItem { get; set; }
    public List<Option<StockMovementTypeDto?>> MoveTypeOptions { get; } =
    [
        new(null, "(tüm işlemler)"),
        .. new[] { StockMovementTypeDto.Purchase, StockMovementTypeDto.Sale, StockMovementTypeDto.Waste, StockMovementTypeDto.Production, StockMovementTypeDto.CountAdjustment }
            .Select(t => new Option<StockMovementTypeDto?>(t, MovementRow.TypeName(t))),
    ];
    public ObservableCollection<Option<Guid?>> MoveItemOptions { get; } = [];
    [ObservableProperty] public partial string? MovementsSummary { get; set; }

    // ── Kâr ──
    [ObservableProperty] public partial DateTime ProfitFrom { get; set; } = DateTime.Today.AddDays(-6);
    [ObservableProperty] public partial DateTime ProfitTo { get; set; } = DateTime.Today;
    [ObservableProperty] public partial ProfitReportDto? Profit { get; set; }
    [ObservableProperty] public partial string? ProfitSummary { get; set; }
    [ObservableProperty] public partial string? ProfitLosses { get; set; }

    public override async Task OnShownAsync()
    {
        Session.Hub.StockChanged += OnStockChanged;
        await Shell.RunAsync(LoadItemsAsync);
    }

    public override void OnHidden() => Session.Hub.StockChanged -= OnStockChanged;

    /// <summary>Başka ekranda satış / giriş oldu: düzenlenmemiş kalem varsa durum yenilenir.</summary>
    private void OnStockChanged() => ShellViewModel.OnUi(async () =>
    {
        if (Items.Any(i => i.IsDirty)) return;
        try { await LoadItemsAsync(); } catch (Services.ApiException) { }
    });

    [RelayCommand] private Task BackAsync() => LeaveAsync(Shell.GoHomeAsync);

    private async Task LeaveAsync(Func<Task> go)
    {
        if (Items.Any(i => i.IsDirty) && !await Shell.ConfirmAsync("Kaydedilmemiş değişiklikler", "Stok kalemlerinde kaydedilmemiş değişiklik var. Çıkılsın mı?")) return;
        await go();
    }

    [RelayCommand] private Task RefreshAsync() => Shell.RunAsync(LoadItemsAsync);

    private async Task LoadItemsAsync()
    {
        var list = await Api.GetAsync<List<StockItemDto>>("/api/stock/items");
        var unsaved = Items.Where(i => i.Id == Guid.Empty).ToList();
        Items.Clear();
        foreach (var d in list) Items.Add(StockItemRow.From(d));
        foreach (var u in unsaved) Items.Add(u);
        MoveItemOptions.Clear();
        MoveItemOptions.Add(new(null, "(tüm kalemler)"));
        foreach (var i in Items.Where(i => i.Id != Guid.Empty)) MoveItemOptions.Add(new(i.Id, i.Name));
        RefreshRecipeItemOptions();
        OnPropertyChanged(nameof(StatusItems));
        OnPropertyChanged(nameof(StatusSummary));
        OnPropertyChanged(nameof(SemiItems));
    }

    private StockItemRow? ItemOf(Guid id) => Items.FirstOrDefault(i => i.Id == id);

    // ── Stok kalemleri sekmesi ──

    [RelayCommand]
    private void AddItem()
    {
        var row = new StockItemRow { Name = "Yeni kalem", Unit = StockUnitDto.Gram, IsDirty = true };
        Items.Add(row);
    }

    [RelayCommand]
    private Task SaveItemsAsync() => Shell.RunAsync(async () =>
    {
        var dirty = Items.Where(i => i.IsDirty).ToList();
        if (dirty.Count == 0) { Shell.Toast("Değişiklik yok."); return; }
        foreach (var row in dirty)
        {
            row.Id = await Api.PostAsync<Guid>("/api/stock/items", row.ToDto());
            row.MarkClean();
        }
        await LoadItemsAsync();
        Shell.Toast($"{dirty.Count} kalem kaydedildi.");
    });

    [RelayCommand]
    private async Task DeleteItemAsync(StockItemRow row)
    {
        if (row.Id == Guid.Empty) { Items.Remove(row); return; }
        if (!await Shell.ConfirmAsync("Silme Onayı", $"\"{row.Name}\" stok kalemi silinsin mi?\n\nHareketi varsa geçmiş raporlar bozulmasın diye sadece gizlenir.")) return;
        await Shell.RunAsync(async () =>
        {
            var r = await Api.DeleteAsync<MessageDto>($"/api/stock/items/{row.Id}");
            Items.Remove(row);
            await LoadItemsAsync();
            Shell.Toast(r.Message);
        });
    }

    // ── Giriş / çıkış diyalogları ──

    [RelayCommand] private Task PurchaseAsync() => EntryAsync(StockMovementTypeDto.Purchase);
    [RelayCommand] private Task WasteAsync() => EntryAsync(StockMovementTypeDto.Waste);
    [RelayCommand] private Task ProduceAsync() => EntryAsync(StockMovementTypeDto.Production);

    private async Task EntryAsync(StockMovementTypeDto type)
    {
        if (Items.Any(i => i.IsDirty)) { Shell.Toast("Önce stok kalemlerindeki değişiklikleri kaydedin.", isError: true); return; }
        var choices = Items.Where(i => i.IsActive && i.Id != Guid.Empty && (type != StockMovementTypeDto.Production || i.IsSemiFinished)).ToList();
        if (choices.Count == 0)
        {
            Shell.Toast(type == StockMovementTypeDto.Production
                ? "Önce \"Stok Kalemleri\" sekmesinde bir ara ürün (sos, harç...) tanımlayıp tarifini girin."
                : "Önce \"Stok Kalemleri\" sekmesinde kalem ekleyin.", isError: true);
            return;
        }
        if (await Shell.ShowAsync<bool?>(new StockEntryDialogViewModel(Shell, type, choices)) == true)
            await Shell.RunAsync(LoadItemsAsync);
    }

    [RelayCommand]
    private async Task CountAsync()
    {
        if (Items.Any(i => i.IsDirty)) { Shell.Toast("Önce stok kalemlerindeki değişiklikleri kaydedin.", isError: true); return; }
        var active = Items.Where(i => i.IsActive && i.Id != Guid.Empty).ToList();
        if (active.Count == 0) { Shell.Toast("Sayılacak stok kalemi yok.", isError: true); return; }
        if (await Shell.ShowAsync<bool?>(new StockCountDialogViewModel(Shell, active)) == true)
            await Shell.RunAsync(LoadItemsAsync);
    }

    // ── Reçeteler ──

    partial void OnSelectedTabChanged(int value)
    {
        if (value == TabRecipes && Costs.Count == 0) _ = Shell.RunAsync(LoadCostsAsync);
        if (value == TabMovements && Movements.Count == 0) _ = Shell.RunAsync(LoadMovementsAsync);
    }

    [RelayCommand] private Task ReloadCostsAsync() => Shell.RunAsync(LoadCostsAsync);

    private async Task LoadCostsAsync()
    {
        var selected = SelectedCost?.Dto.ProductId;
        Costs.Clear();
        foreach (var c in await Api.GetAsync<List<ProductCostDto>>("/api/stock/costs")) Costs.Add(new ProductCostRow(c));
        OnPropertyChanged(nameof(FilteredCosts));
        if (selected is { } id && Costs.FirstOrDefault(c => c.Dto.ProductId == id) is { } fresh)
        {
            // Seçim korunur, reçete yeniden yüklenmez (ekrandaki satırlar zaten kaydedilen hâli); sadece maliyet özeti yenilenir
            _suppressRecipeLoad = true;
            try { SelectedCost = fresh; } finally { _suppressRecipeLoad = false; }
            RecipeHint = HintFor(fresh);
        }
    }

    private bool _suppressRecipeLoad;

    private void RefreshRecipeItemOptions()
    {
        var selected = RecipeLines.Select(l => l.StockItemId).ToList();
        RecipeItemOptions.Clear();
        foreach (var i in Items.Where(i => i.Id != Guid.Empty && (i.IsActive || selected.Contains(i.Id)) && !(RecipeForSemi && i.IsSemiFinished)))
            RecipeItemOptions.Add(new(i.Id, $"{i.Name} ({i.BaseUnitName})"));
    }

    private static string HintFor(ProductCostRow c) =>
        (c.Dto.IsCombo
            ? "Menü paketi: içindeki ürünlerin reçeteleri otomatik düşer. Buraya sadece pakete özel malzemeyi (kutu, peçete...) girin.\n"
            : "Miktarlar 1 \"Normal\" porsiyon içindir; yarım / büyük porsiyon, ürünün reçete çarpanıyla hesaplanır.\n")
        + c.PortionsText;

    private async Task LoadProductRecipeAsync(ProductCostRow c)
    {
        var recipe = await Api.GetAsync<RecipeDto>($"/api/stock/products/{c.Dto.ProductId}/recipe");
        FillRecipe(recipe);
        RecipeTitle = c.Name;
        RecipeHint = HintFor(c);
    }

    private async Task LoadSemiRecipeAsync(StockItemRow s)
    {
        var recipe = await Api.GetAsync<RecipeDto>($"/api/stock/items/{s.Id}/recipe");
        FillRecipe(recipe);
        RecipeTitle = s.Name;
        RecipeHint = $"Tarif {StockUnits.Format(s.RecipeYield, s.Unit)} {s.Name} verir (verimi \"Stok Kalemleri\" sekmesinden değiştirin). " +
                     "Üretim yapınca bu malzemeler stoktan düşer, ara ürün stoğa girer.";
    }

    private void FillRecipe(RecipeDto recipe)
    {
        RecipeLines.Clear();
        foreach (var l in recipe.Lines) AddLine(new RecipeLineRow(ItemOf) { StockItemId = l.StockItemId, Quantity = l.Quantity, WastePercent = l.WastePercent });
        RefreshRecipeItemOptions();
        OnPropertyChanged(nameof(RecipeTotalText));
    }

    private void AddLine(RecipeLineRow row)
    {
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RecipeLineRow.Cost)) OnPropertyChanged(nameof(RecipeTotalText)); };
        RecipeLines.Add(row);
    }

    [RelayCommand]
    private void AddRecipeLine()
    {
        if (!HasRecipeTarget) return;
        if (RecipeItemOptions.Count == 0) { Shell.Toast("Önce \"Stok Kalemleri\" sekmesinde malzeme ekleyin.", isError: true); return; }
        AddLine(new RecipeLineRow(ItemOf) { StockItemId = RecipeItemOptions[0].Value });
        OnPropertyChanged(nameof(RecipeTotalText));
    }

    [RelayCommand]
    private void RemoveRecipeLine(RecipeLineRow row)
    {
        RecipeLines.Remove(row);
        OnPropertyChanged(nameof(RecipeTotalText));
    }

    [RelayCommand]
    private Task SaveRecipeAsync() => Shell.RunAsync(async () =>
    {
        var lines = RecipeLines.Where(l => l.StockItemId is not null).ToList();
        if (lines.Any(l => l.Quantity <= 0)) { Shell.Toast("Her malzemenin miktarı sıfırdan büyük olmalı.", isError: true); return; }
        var dto = new RecipeDto(lines.Select(l => new RecipeLineDto(l.StockItemId!.Value, l.Quantity, l.WastePercent)).ToList());
        if (RecipeForSemi && SelectedSemi is { } s)
        {
            await Api.PostAsync($"/api/stock/items/{s.Id}/recipe", dto);
            Shell.Toast($"{s.Name} tarifi kaydedildi.");
            await LoadItemsAsync();
        }
        else if (SelectedCost is { } c)
        {
            await Api.PostAsync($"/api/stock/products/{c.Dto.ProductId}/recipe", dto);
            Shell.Toast($"{c.Name} reçetesi kaydedildi.");
            await LoadCostsAsync();
        }
    });

    // ── Hareketler ──

    [RelayCommand] private Task ShowMovementsAsync() => Shell.RunAsync(LoadMovementsAsync);

    private async Task LoadMovementsAsync()
    {
        var url = $"/api/stock/movements?from={MoveFrom:yyyy-MM-dd}&to={MoveTo:yyyy-MM-dd}"
                  + (MoveItem is { } i ? $"&item={i}" : "") + (MoveType is { } t ? $"&type={t}" : "");
        var list = await Api.GetAsync<List<StockMovementDto>>(url);
        Movements.Clear();
        foreach (var m in list) Movements.Add(new MovementRow(m));
        var inValue = Movements.Where(m => m.Dto.Type == StockMovementTypeDto.Purchase).Sum(m => m.Value);
        var outValue = -Movements.Where(m => m.Dto.Type is StockMovementTypeDto.Sale).Sum(m => m.Value);
        var waste = -Movements.Where(m => m.Dto.Type is StockMovementTypeDto.Waste).Sum(m => m.Value);
        MovementsSummary = $"{Movements.Count} hareket  ·  alış {inValue:N2} ₺  ·  satışta kullanılan {outValue:N2} ₺  ·  fire {waste:N2} ₺"
                           + (list.Count >= 2000 ? "  ·  (ilk 2000 hareket gösteriliyor, aralığı daraltın)" : "");
    }

    // ── Kâr ──

    [RelayCommand]
    private Task LoadProfitAsync() => Shell.RunAsync(async () =>
    {
        var r = Profit = await Api.GetAsync<ProfitReportDto>($"/api/stock/profit?from={ProfitFrom:yyyy-MM-dd}&to={ProfitTo:yyyy-MM-dd}");
        ProfitSummary = $"Satış (KDV hariç) {r.Revenue:N2} ₺  ·  maliyet {r.Cost:N2} ₺  ·  brüt kâr {r.Profit:N2} ₺"
                        + (r.MarginPercent is { } m ? $"  (%{m:0})" : "");
        var losses = new List<string>();
        if (r.ComplimentaryCost > 0) losses.Add($"ikramların maliyeti {r.ComplimentaryCost:N2} ₺");
        if (r.CancelledCost > 0) losses.Add($"gönderildikten sonra iptal edilenler {r.CancelledCost:N2} ₺");
        if (r.WasteCost > 0) losses.Add($"fire / zayi {r.WasteCost:N2} ₺");
        if (r.CountDifference != 0) losses.Add(r.CountDifference < 0 ? $"sayım eksiği {-r.CountDifference:N2} ₺" : $"sayım fazlası {r.CountDifference:N2} ₺");
        ProfitLosses = (losses.Count > 0 ? "Kayıplar: " + string.Join("  ·  ", losses) : "Bu dönemde ikram, iptal, fire veya sayım farkı yok.")
                       + (r.ProductsWithoutRecipe > 0 ? $"\n{r.ProductsWithoutRecipe} üründe reçete yok: maliyetleri 0 görünür (Reçeteler sekmesinden girin)." : "");
    });
}

// ── Diyaloglar ────────────────────────────────────────────────────

public sealed partial class StockEntryLineRow(Func<Guid, StockItemRow?> itemOf) : ObservableObject
{
    [ObservableProperty] public partial Guid? StockItemId { get; set; }
    [ObservableProperty] public partial string QuantityText { get; set; } = "";
    [ObservableProperty] public partial string TotalText { get; set; } = "";
    public StockItemRow? Item => StockItemId is { } id ? itemOf(id) : null;
    public string UnitText => Item?.UnitName ?? "";
    public string StockText => Item is { } i ? $"stokta {i.QuantityText}" : "";
    partial void OnStockItemIdChanged(Guid? value) { OnPropertyChanged(nameof(UnitText)); OnPropertyChanged(nameof(StockText)); }
}

/// <summary>Alış, fire / zayi veya ara ürün üretimi. Miktarlar ekran biriminde (kg / lt / adet) girilir.</summary>
public sealed partial class StockEntryDialogViewModel : DialogViewModel
{
    private readonly ShellViewModel _shell;
    private readonly Dictionary<Guid, StockItemRow> _items;

    public StockEntryDialogViewModel(ShellViewModel shell, StockMovementTypeDto type, IReadOnlyList<StockItemRow> items)
    {
        _shell = shell;
        Type = type;
        _items = items.ToDictionary(i => i.Id);
        ItemOptions = items.Select(i => new Option<Guid?>(i.Id, i.Name)).ToList();
        Title = type switch
        {
            StockMovementTypeDto.Purchase => "Alış Girişi (fatura / irsaliye)",
            StockMovementTypeDto.Waste => "Fire / Zayi",
            _ => "Ara Ürün Üretimi",
        };
        Hint = type switch
        {
            StockMovementTypeDto.Purchase => "Miktarı kg / lt / adet olarak, tutarı satırın KDV hariç toplamı olarak yazın (örn. 5 kg domates, 150 ₺). Ortalama maliyet otomatik güncellenir.",
            StockMovementTypeDto.Waste => "Bozulan, dökülen, yanan malzeme. Sebep zorunludur; raporlarda kayıp olarak görünür.",
            _ => "Üretilen miktarı yazın (örn. 2 kg sos). Tarifteki malzemeler stoktan düşer, ara ürün stoğa girer.",
        };
        AddLine();
    }

    public StockMovementTypeDto Type { get; }
    public bool IsPurchase => Type == StockMovementTypeDto.Purchase;
    public string Hint { get; }
    public string NoteLabel => Type == StockMovementTypeDto.Waste ? "Sebep (zorunlu)" : "Not (tedarikçi, fatura no...)";
    public List<Option<Guid?>> ItemOptions { get; }
    public ObservableCollection<StockEntryLineRow> Lines { get; } = [];
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    [RelayCommand]
    private void AddLine() => Lines.Add(new StockEntryLineRow(id => _items.GetValueOrDefault(id)) { StockItemId = Lines.Count == 0 ? ItemOptions[0].Value : null });

    [RelayCommand] private void RemoveLine(StockEntryLineRow row) => Lines.Remove(row);

    [RelayCommand]
    private Task SaveAsync() => _shell.RunAsync(async () =>
    {
        Error = null;
        var lines = new List<StockEntryLine>();
        foreach (var l in Lines.Where(l => l.StockItemId is not null || l.QuantityText.Length > 0))
        {
            if (l.Item is not { } item) { Error = "Her satırda bir kalem seçin."; return; }
            if (!Num.TryParse(l.QuantityText, out var qty) || qty <= 0) { Error = $"{item.Name}: miktarı yazın (örn. 2,5)."; return; }
            decimal? total = null;
            if (IsPurchase)
            {
                if (!Num.TryParse(l.TotalText, out var t) || t < 0) { Error = $"{item.Name}: tutarı yazın (KDV hariç, ₺)."; return; }
                total = t;
            }
            lines.Add(new StockEntryLine(item.Id, qty * StockUnits.DisplayFactor(item.Unit), total));
        }
        if (lines.Count == 0) { Error = "En az bir satır girin."; return; }
        if (Type == StockMovementTypeDto.Waste && string.IsNullOrWhiteSpace(Note)) { Error = "Fire / zayi sebebini yazın."; return; }
        await _shell.Session.Api.PostAsync("/api/stock/entries", new StockEntryRequest(Type, lines, Note));
        _shell.Toast($"{Title}: {lines.Count} satır kaydedildi.");
        Close(true);
    });
}

public sealed partial class StockCountRow(StockItemRow item) : ObservableObject
{
    public StockItemRow Item { get; } = item;
    public string Name => Item.Name;
    public string SystemText => Item.QuantityText;
    public string UnitText => Item.UnitName;
    /// <summary>Boş bırakılan kalem sayılmamış sayılır, değişmez.</summary>
    [ObservableProperty] public partial string CountedText { get; set; } = "";
    public string DiffText => Num.TryParse(CountedText, out var c)
        ? (c * StockUnits.DisplayFactor(Item.Unit) - Item.Quantity) is var d && d == 0 ? "fark yok"
            : $"{(d > 0 ? "+" : "")}{StockUnits.Format(d, Item.Unit)}  ({d * Item.AverageUnitCost:N2} ₺)"
        : "";
    partial void OnCountedTextChanged(string value) => OnPropertyChanged(nameof(DiffText));
}

/// <summary>Sayım: sayılan miktarlar girilir, sistemle fark "sayım farkı" olarak kaydedilir.</summary>
public sealed partial class StockCountDialogViewModel : DialogViewModel
{
    private readonly ShellViewModel _shell;

    public StockCountDialogViewModel(ShellViewModel shell, IReadOnlyList<StockItemRow> items)
    {
        _shell = shell;
        Title = "Stok Sayımı";
        Rows = items.OrderBy(i => i.Name, StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), true)).Select(i => new StockCountRow(i)).ToList();
    }

    public List<StockCountRow> Rows { get; }
    [ObservableProperty] public partial string Filter { get; set; } = "";
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }
    public IEnumerable<StockCountRow> FilteredRows => Rows.Where(r => Filter.Length == 0 || r.Name.Contains(Filter, StringComparison.CurrentCultureIgnoreCase));
    partial void OnFilterChanged(string value) => OnPropertyChanged(nameof(FilteredRows));

    [RelayCommand]
    private async Task SaveAsync()
    {
        Error = null;
        var lines = new List<StockCountLine>();
        foreach (var r in Rows.Where(r => r.CountedText.Trim().Length > 0))
        {
            if (!Num.TryParse(r.CountedText, out var c) || c < 0) { Error = $"{r.Name}: sayılan miktarı doğru yazın (örn. 2,5)."; return; }
            lines.Add(new StockCountLine(r.Item.Id, c * StockUnits.DisplayFactor(r.Item.Unit)));
        }
        if (lines.Count == 0) { Error = "Sayılan kalemlerin miktarını yazın (boş bırakılan değişmez)."; return; }
        if (!await _shell.ConfirmAsync("Sayımı Kaydet", $"{lines.Count} kalemin sayımı kaydedilsin mi?\n\nFarklar \"sayım farkı\" olarak stoka işlenir.")) return;
        await _shell.RunAsync(async () =>
        {
            var r = await _shell.Session.Api.PostAsync<StockCountResult>("/api/stock/count", new StockCountRequest(lines, Note));
            _shell.Toast(r.Changed == 0 ? "Sayım kaydedildi: fark yok."
                : $"Sayım kaydedildi: {r.Changed} kalemde fark  ·  eksik {r.LossValue:N2} ₺  ·  fazla {r.GainValue:N2} ₺");
            Close(true);
        });
    }
}
