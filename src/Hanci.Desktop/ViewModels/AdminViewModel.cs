using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Yönetim: menü, salon, personel, yazıcı/cihaz, ödeme tipleri, ayarlar. Her sekme kendi listesini yükler ve kaydeder.</summary>
public sealed partial class AdminViewModel(ShellViewModel shell, int initialTab = 0) : PageViewModel(shell)
{
    // Sekme sırası: 0 Kategoriler, 1 Ürünler, 2 Seçenekler, 3 Salon ve Masalar, 4 Personel, 5 Yazıcı ve Cihazlar, 6 Ödeme ve Fiyat, 7 Müşteriler, 8 Ayarlar, 9 QR Menü, 10 Patron Sayfası, 11 Telegram
    public const int TabProducts = 1, TabAreas = 3, TabUsers = 4, TabDevices = 5, TabPayments = 6, TabCustomers = 7, TabSettings = 8;
    [ObservableProperty] public partial int SelectedTab { get; set; } = initialTab;

    public bool CanMenu => Session.Can(Permissions.ManageMenu);
    public bool CanSettings => Session.Can(Permissions.ManageSettings);
    public bool CanUsers => Session.Can(Permissions.ManageUsers);
    public bool CanStock => Session.Can(Permissions.ManageStock);

    // Ortak seçim listeleri (ComboBox'lar için). Boş seçenek: Guid? = null
    public ObservableCollection<Option<Guid?>> StationOptions { get; } = [];
    public ObservableCollection<Option<Guid?>> PrinterOptions { get; } = [];
    public ObservableCollection<Option<Guid?>> PriceListOptions { get; } = [];
    public ObservableCollection<Option<Guid?>> ParentCategoryOptions { get; } = [];
    public ObservableCollection<Option<Guid>> CategoryOptions { get; } = [];
    public ObservableCollection<Option<Guid>> AreaOptions { get; } = [];
    public ObservableCollection<Option<Guid>> RoleOptions { get; } = [];
    /// <summary>Menü paketine konabilecek ürünler (paket olmayanlar).</summary>
    public ObservableCollection<Option<Guid>> ComboProductOptions { get; } = [];
    /// <summary>Seçeneğin bağlanabileceği ürünler (paket içeceği gibi).</summary>
    public ObservableCollection<Option<Guid?>> LinkedProductOptions { get; } = [];
    public ObservableCollection<Option<Guid?>> StockItemOptions { get; } = [];
    public List<Option<PrinterConnectionDto>> ConnectionOptions { get; } = [new(PrinterConnectionDto.Network, "Ağ (IP)"), new(PrinterConnectionDto.WindowsDriver, "Windows yazıcısı (USB)")];
    public List<Option<int>> PaperOptions { get; } = [new(80, "80 mm"), new(58, "58 mm")];
    public List<Option<TerminalTypeDto>> TerminalTypeOptions { get; } = [new(TerminalTypeDto.Main, "Ana PC / Kasa"), new(TerminalTypeDto.Waiter, "Garson"), new(TerminalTypeDto.KitchenDisplay, "Mutfak ekranı")];
    public List<Option<PaymentKindDto>> PaymentKindOptions { get; } = [new(PaymentKindDto.Cash, "Nakit"), new(PaymentKindDto.Card, "Kart"), new(PaymentKindDto.MealVoucher, "Yemek kartı"), new(PaymentKindDto.Other, "Diğer"),
        new(PaymentKindDto.OnAccount, "Veresiye (cari)"), new(PaymentKindDto.Loyalty, "Puan")];
    public List<Option<TableShapeDto>> ShapeOptions { get; } = [new(TableShapeDto.Square, "Kare"), new(TableShapeDto.Round, "Yuvarlak"), new(TableShapeDto.Rectangle, "Dikdörtgen")];

    // Sekme verileri
    public ObservableCollection<CategoryRow> Categories { get; } = [];
    public ObservableCollection<AdminProduct> Products { get; } = [];
    public ObservableCollection<ModifierGroupRow> ModifierGroups { get; } = [];
    public ObservableCollection<AreaRow> Areas { get; } = [];
    public ObservableCollection<TableRow> Tables { get; } = [];
    public ObservableCollection<UserRow> Users { get; } = [];
    public ObservableCollection<RoleRow> Roles { get; } = [];
    public ObservableCollection<PrinterRow> Printers { get; } = [];
    public ObservableCollection<StationRow> Stations { get; } = [];
    public ObservableCollection<TerminalRow> Terminals { get; } = [];
    public ObservableCollection<PaymentMethodRow> PaymentMethods { get; } = [];
    public ObservableCollection<CustomerRow> Customers { get; } = [];
    [ObservableProperty] public partial string CustomerSearch { get; set; } = "";
    public ObservableCollection<PriceListRow> PriceLists { get; } = [];
    public ObservableCollection<SettingRow> Settings { get; } = [];
    public ObservableCollection<FailedTicket> FailedTickets { get; } = [];

    [ObservableProperty] public partial AdminProduct? SelectedProduct { get; set; }
    [ObservableProperty] public partial ProductEditor? Product { get; set; }
    [ObservableProperty] public partial Guid? ProductPriceListId { get; set; }
    [ObservableProperty] public partial Guid? ProductCategoryFilter { get; set; }
    [ObservableProperty] public partial ModifierGroupRow? SelectedModifierGroup { get; set; }
    [ObservableProperty] public partial RoleRow? SelectedRole { get; set; }
    [ObservableProperty] public partial UserRow? SelectedUser { get; set; }
    [ObservableProperty] public partial AreaRow? SelectedArea { get; set; }
    [ObservableProperty] public partial string? BackupStatus { get; set; }
    [ObservableProperty] public partial string? BackupCopyStatus { get; set; }
    [ObservableProperty] public partial bool BackupHasError { get; set; }
    public ObservableCollection<BackupFileDto> BackupFiles { get; } = [];

    public ObservableCollection<Option<Guid?>> ProductFilterOptions { get; } = [];

    public IEnumerable<AdminProduct> FilteredProducts =>
        ProductCategoryFilter is { } c ? Products.Where(p => p.CategoryId == c) : Products;

    // DataGrid'de düzenleme için gerçek bir liste olmalı (LINQ sorgusu düzenlenemez, hata verir).
    public List<TableRow> AreaTables => SelectedArea is { } a ? Tables.Where(t => t.AreaId == a.Id).ToList() : [];

    partial void OnProductCategoryFilterChanged(Guid? value) => OnPropertyChanged(nameof(FilteredProducts));
    partial void OnSelectedAreaChanged(AreaRow? value) => OnPropertyChanged(nameof(AreaTables));
    partial void OnSelectedProductChanged(AdminProduct? value) { if (value is not null) EditProduct(value); }
    partial void OnProductPriceListIdChanged(Guid? value)
    {
        if (Product is null || value is not { } id) return;
        foreach (var p in Product.Portions) p.ShowPriceList(id);
    }

    public override async Task OnShownAsync() => await ReloadAllAsync();

    [RelayCommand]
    private async Task ReloadAllAsync()
    {
        if (CanSettings)
        {
            Fill(Printers, await Api.GetAsync<List<AdminPrinter>>("/api/admin/printers"), PrinterRow.From);
            Fill(Stations, await Api.GetAsync<List<AdminStation>>("/api/admin/stations"), StationRow.From);
            Fill(Terminals, await Api.GetAsync<List<AdminTerminal>>("/api/admin/terminals"), TerminalRow.From);
            Fill(PaymentMethods, await Api.GetAsync<List<AdminPaymentMethod>>("/api/admin/payment-methods"), PaymentMethodRow.From);
            Fill(Areas, await Api.GetAsync<List<AdminArea>>("/api/admin/areas"), AreaRow.From);
            Fill(Tables, await Api.GetAsync<List<AdminTable>>("/api/admin/tables"), TableRow.From);
            SelectedArea ??= Areas.FirstOrDefault();
            OnPropertyChanged(nameof(AreaTables));
            await LoadSettingsAsync();
            await LoadQrMenuAsync();
            await LoadPatronAsync();
            await LoadTelegramAsync();
            await LoadOffsiteAsync();
            LoadCustomerDisplay();
            await LoadCustomersAsync();
        }
        if (CanMenu)
        {
            Fill(PriceLists, await Api.GetAsync<List<AdminPriceList>>("/api/admin/price-lists"), PriceListRow.From);
            Fill(Categories, await Api.GetAsync<List<AdminCategory>>("/api/admin/categories"), CategoryRow.From);
            Fill(ModifierGroups, await Api.GetAsync<List<AdminModifierGroup>>("/api/admin/modifier-groups"), ModifierGroupRow.From);
            Products.Clear();
            foreach (var p in await Api.GetAsync<List<AdminProduct>>("/api/admin/products")) Products.Add(p);
            OnPropertyChanged(nameof(FilteredProducts));
            if (CanStock)
            {
                StockItemOptions.Clear();
                StockItemOptions.Add(new(null, "(yok)"));
                foreach (var s in (await Api.GetAsync<List<StockItemDto>>("/api/stock/items")).Where(s => s.IsActive))
                    StockItemOptions.Add(new(s.Id, $"{s.Name} ({StockUnits.BaseName(s.Unit)})"));
            }
            if (!CanSettings)
            {
                // Hazırlama yerleri listesi ayar yetkisi ister; yetki yoksa ürünlerde sadece "(hiçbir yere)" görünür.
                try { Fill(Stations, await Api.GetAsync<List<AdminStation>>("/api/admin/stations"), StationRow.From); }
                catch (Services.ApiException) { Stations.Clear(); }
            }
        }
        if (CanUsers)
        {
            Fill(Roles, await Api.GetAsync<List<AdminRole>>("/api/admin/roles"), RoleRow.From);
            Fill(Users, await Api.GetAsync<List<AdminUser>>("/api/admin/users"), UserRow.From);
            // Yenilemeden sonra eski (listede olmayan) satır değil, aynı rolün yeni satırı gösterilsin
            SelectedRole = Roles.FirstOrDefault(r => r.Id == SelectedRole?.Id) ?? Roles.FirstOrDefault();
            OnPropertyChanged(nameof(RoleUsersText));
        }
        RebuildOptions();
    }

    private static void Fill<TDto, TRow>(ObservableCollection<TRow> target, IEnumerable<TDto> source, Func<TDto, TRow> map)
    {
        target.Clear();
        foreach (var item in source) target.Add(map(item));
    }

    private void RebuildOptions()
    {
        static void Set<T>(ObservableCollection<Option<T>> list, IEnumerable<Option<T>> items) { list.Clear(); foreach (var i in items) list.Add(i); }
        Set(StationOptions, [new(null, "(hiçbir yere gitmez)"), .. Stations.Select(s => new Option<Guid?>(s.Id, s.Name))]);
        Set(PrinterOptions, [new(null, "(yok)"), .. Printers.Select(p => new Option<Guid?>(p.Id, p.Name))]);
        Set(PriceListOptions, [new(null, "(varsayılan)"), .. PriceLists.Select(p => new Option<Guid?>(p.Id, p.Name))]);
        Set(ParentCategoryOptions, [new(null, "(ana kategori)"), .. Categories.Select(c => new Option<Guid?>(c.Id, c.Name))]);
        Set(CategoryOptions, Categories.Where(c => c.Id != Guid.Empty).Select(c => new Option<Guid>(c.Id, c.Name)));
        var filter = ProductCategoryFilter;
        Set(ProductFilterOptions, [new(null, "(tüm kategoriler)"), .. Categories.Where(c => c.Id != Guid.Empty).Select(c => new Option<Guid?>(c.Id, c.Name))]);
        ProductCategoryFilter = ProductFilterOptions.Any(o => o.Value == filter) ? filter : null;
        Set(AreaOptions, Areas.Select(a => new Option<Guid>(a.Id, a.Name)));
        Set(RoleOptions, Roles.Select(r => new Option<Guid>(r.Id, r.Name)));
        RefreshProductOptions();
        ProductPriceListId ??= PriceLists.FirstOrDefault(p => p.IsDefault)?.Id;
    }

    /// <summary>Değişmiş satırları sırayla kaydeder; yeni eklenenler sunucudan dönen Id'yi alır.</summary>
    private async Task SaveRowsAsync<TRow>(IEnumerable<TRow> rows, string path, Func<TRow, object> toDto) where TRow : EditableRow
    {
        var dirty = rows.Where(r => r.IsDirty).ToList();
        if (dirty.Count == 0) { Shell.Toast("Değişiklik yok."); return; }
        foreach (var row in dirty)
        {
            var id = await Api.PostAsync<Guid>(path, toDto(row));
            row.Id = id;
            row.MarkClean();
        }
        Shell.Toast($"{dirty.Count} kayıt kaydedildi.");
        RebuildOptions();
    }

    /// <summary>
    /// Satır silme: hiç kaydedilmemiş satır sadece listeden kalkar. Kayıtlı satır onaydan sonra sunucuda silinir;
    /// geçmişte kullanıldıysa sunucu onu "silindi" işaretler (eski raporlarda adı korunur).
    /// </summary>
    private async Task<bool> DeleteRowAsync<TRow>(IList<TRow> list, TRow row, string path, string what) where TRow : EditableRow
    {
        if (row.Id == Guid.Empty) { list.Remove(row); return true; }
        if (!await Shell.ConfirmAsync("Silme Onayı", $"{what} silinsin mi?\n\nBu işlem geri alınamaz.")) return false;
        return await Shell.RunAsync(async () =>
        {
            var result = await Api.DeleteAsync<MessageDto>($"{path}/{row.Id}");
            list.Remove(row);
            RebuildOptions();
            Shell.Toast(result.Message);
        });
    }

    // ── Müşteriler ────────────────────────────────────────────────

    private async Task LoadCustomersAsync() =>
        Fill(Customers, await Api.GetAsync<List<AdminCustomer>>($"/api/admin/customers?q={Uri.EscapeDataString(CustomerSearch.Trim())}"), CustomerRow.From);

    [RelayCommand]
    private async Task SearchCustomersAsync()
    {
        if (Customers.Any(c => c.IsDirty) && !await Shell.ConfirmAsync("Kaydedilmemiş değişiklikler", "Müşterilerde kaydedilmemiş değişiklik var. Yine de aransın mı?")) return;
        await Shell.RunAsync(LoadCustomersAsync);
    }

    [RelayCommand]
    private void AddCustomer()
    {
        var row = new CustomerRow { Name = "Yeni Müşteri" };
        Customers.Insert(0, row);
    }

    [RelayCommand] private Task SaveCustomersAsync() => Shell.RunAsync(() => SaveRowsAsync(Customers, "/api/admin/customers", r => r.ToDto()));
    [RelayCommand] private Task DeleteCustomerAsync(CustomerRow row) => DeleteRowAsync(Customers, row, "/api/admin/customers", $"\"{row.Name}\" müşterisi");

    /// <summary>Veresiye (cari) ve puan hesabı: bakiye, limit, tahsilat, düzeltme, hareketler.</summary>
    [RelayCommand]
    private async Task OpenCustomerAccountAsync(CustomerRow row)
    {
        if (row.Id == Guid.Empty || row.IsDirty) { Shell.Toast("Önce müşteriyi kaydedin.", isError: true); return; }
        await CustomerAccountDialogViewModel.ShowAsync(Shell, row.Id);
        await Shell.RunAsync(LoadCustomersAsync);
    }

    /// <summary>KVKK "verilerimi silin": ad, telefon, adres her yerden silinir; tutarlar raporda kalır.</summary>
    [RelayCommand]
    private async Task ForgetCustomerAsync(CustomerRow row)
    {
        if (row.Id == Guid.Empty) { Customers.Remove(row); return; }
        if (!await Shell.ConfirmAsync("KVKK: Müşteri Verisini Sil",
                $"\"{row.Name}\" ({row.Phone}) müşterisinin adı, telefonu ve adresi müşteri kartından, geçmiş siparişlerden, rezervasyonlardan ve arama kayıtlarından silinecek.\n\n" +
                "Satış tutarları raporlarda kalır ama kişiyle bağı kalmaz. Bu işlem GERİ ALINAMAZ.")) return;
        var reason = await Shell.ShowAsync<string>(new TextDialogViewModel("Silme Sebebi", "Kayıt için sebep", ["Müşteri talebi", "Saklama süresi doldu"]));
        if (reason is null) return;
        await Shell.RunAsync(async () =>
        {
            var result = await Api.PostAsync<MessageDto>($"/api/admin/customers/{row.Id}/forget", new ForgetCustomerRequest(reason));
            Customers.Remove(row);
            Shell.Toast(result.Message);
        });
    }

    // ── Kategoriler ───────────────────────────────────────────────

    [RelayCommand] private Task DeleteCategoryAsync(CategoryRow row) => DeleteRowAsync(Categories, row, "/api/admin/categories", $"\"{row.Name}\" kategorisi");

    [RelayCommand] private void AddCategory() => Categories.Add(new CategoryRow { Name = "Yeni Kategori", SortOrder = Categories.Count });

    // ── Toplu fiyat ve Excel'den menü ────────────────────────────

    private async Task ReloadMenuAsync()
    {
        Fill(Categories, await Api.GetAsync<List<AdminCategory>>("/api/admin/categories"), CategoryRow.From);
        Products.Clear();
        foreach (var p in await Api.GetAsync<List<AdminProduct>>("/api/admin/products")) Products.Add(p);
        OnPropertyChanged(nameof(FilteredProducts));
        RebuildOptions();
        if (SelectedProduct is { } sel && Products.FirstOrDefault(p => p.Id == sel.Id) is { } fresh) SelectedProduct = fresh;
        else Product = null;
    }

    [RelayCommand]
    private async Task BulkPriceAsync()
    {
        var dialog = new BulkPriceDialogViewModel(Shell,
            Categories.Where(c => c.Id != Guid.Empty).Select(c => new Option<Guid?>(c.Id, c.Name)),
            PriceLists.Where(p => p.Id != Guid.Empty).Select(p => new Option<Guid>(p.Id, p.Name + (p.IsDefault ? " (varsayılan)" : ""))),
            ProductCategoryFilter, PriceLists.FirstOrDefault(p => p.IsDefault)?.Id);
        if (await Shell.ShowAsync<bool?>(dialog) == true) await Shell.RunAsync(ReloadMenuAsync);
    }

    [RelayCommand]
    private async Task ImportMenuAsync()
    {
        var dialog = new MenuImportDialogViewModel(Shell,
            PriceLists.Where(p => p.Id != Guid.Empty).Select(p => new Option<Guid>(p.Id, p.Name + (p.IsDefault ? " (varsayılan)" : ""))),
            PriceLists.FirstOrDefault(p => p.IsDefault)?.Id);
        if (await Shell.ShowAsync<bool?>(dialog) == true) await Shell.RunAsync(ReloadMenuAsync);
    }
    [RelayCommand] private Task SaveCategoriesAsync() => Shell.RunAsync(() => SaveRowsAsync(Categories, "/api/admin/categories", r => r.ToDto()));

    // ── Ürünler ───────────────────────────────────────────────────

    private void RefreshProductOptions()
    {
        var plain = Products.Where(p => p.ComboComponents is not { Count: > 0 }).OrderBy(p => p.Name, StringComparer.Create(Tr, true)).ToList();
        ComboProductOptions.Clear();
        foreach (var p in plain) ComboProductOptions.Add(new(p.Id, p.Name));
        LinkedProductOptions.Clear();
        LinkedProductOptions.Add(new(null, "(yok)"));
        foreach (var p in plain) LinkedProductOptions.Add(new(p.Id, p.Name));
    }

    private static readonly System.Globalization.CultureInfo Tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    private IReadOnlyList<Option<Guid>> PortionsOf(Guid productId) =>
        Products.FirstOrDefault(p => p.Id == productId)?.Portions.Select(x => new Option<Guid>(x.Id, x.Name)).ToList() ?? [];

    private void EditProduct(AdminProduct p)
    {
        var editor = new ProductEditor
        {
            Id = p.Id, Name = p.Name, CategoryId = p.CategoryId, Description = p.Description, StationId = p.PreparationStationId,
            VatRate = p.VatRate, IsSoldOut = p.IsSoldOut, SortOrder = p.SortOrder, IsActive = p.IsActive,
            CanBeCombo = !UsedInCombo(p.Id),
        };
        foreach (var portion in p.Portions)
        {
            var row = new PortionRow { Id = portion.Id, Name = portion.Name, RecipeMultiplier = portion.RecipeMultiplier };
            foreach (var (k, v) in portion.Prices) row.Prices[k] = v;
            editor.Portions.Add(row);
        }
        AddGroupOptions(editor, p.ModifierGroupIds);
        foreach (var c in p.ComboComponents ?? [])
            editor.ComboComponents.Add(new ComboComponentRow(PortionsOf) { ProductId = c.ProductId, PortionId = c.PortionId, Quantity = c.Quantity });
        ShowPrices(editor);
        Product = editor;
    }

    /// <summary>Başka bir paketin içindeki ürün paket yapılamaz.</summary>
    private bool UsedInCombo(Guid productId) => Products.Any(x => x.ComboComponents?.Any(c => c.ProductId == productId) == true);

    [RelayCommand]
    private void AddComboComponent()
    {
        if (Product is null) return;
        if (Product.Id != Guid.Empty && UsedInCombo(Product.Id)) { Shell.Toast($"{Product.Name} bir menü paketinin içinde; kendisi paket yapılamaz.", isError: true); return; }
        var first = ComboProductOptions.FirstOrDefault(o => o.Value != Product.Id);
        Product.ComboComponents.Add(new ComboComponentRow(PortionsOf) { ProductId = first?.Value });
    }

    [RelayCommand]
    private void RemoveComboComponent(ComboComponentRow row) => Product?.ComboComponents.Remove(row);

    private void AddGroupOptions(ProductEditor editor, IReadOnlyList<Guid> selected)
    {
        foreach (var g in ModifierGroups.Where(g => g.IsActive))
            editor.ModifierGroups.Add(new PermissionOption(g.Id.ToString(), g.Name) { IsChecked = selected.Contains(g.Id) });
    }

    private void ShowPrices(ProductEditor editor)
    {
        if (ProductPriceListId is { } id) foreach (var p in editor.Portions) p.ShowPriceList(id);
    }

    [RelayCommand]
    private void NewProduct()
    {
        if (CategoryOptions.Count == 0) { Shell.Toast("Önce kategori ekleyin.", isError: true); return; }
        SelectedProduct = null;
        var editor = new ProductEditor { Name = "", CategoryId = ProductCategoryFilter ?? CategoryOptions[0].Value };
        editor.Portions.Add(new PortionRow { Name = "Normal" });
        AddGroupOptions(editor, []);
        ShowPrices(editor);
        Product = editor;
    }

    [RelayCommand]
    private void AddPortion()
    {
        if (Product is null) return;
        var row = new PortionRow { Name = Product.Portions.Count == 1 ? "Yarım" : "Yeni porsiyon", RecipeMultiplier = Product.Portions.Count == 1 ? 0.5m : 1 };
        if (ProductPriceListId is { } id) row.ShowPriceList(id);
        Product.Portions.Add(row);
    }

    [RelayCommand]
    private void RemovePortion(PortionRow row)
    {
        if (Product is null || Product.Portions.Count <= 1) { Shell.Toast("En az bir porsiyon kalmalı.", isError: true); return; }
        Product.Portions.Remove(row);
    }

    [RelayCommand]
    private Task SaveProductAsync() => Shell.RunAsync(async () =>
    {
        if (Product is null) return;
        var id = await Api.PostAsync<Guid>("/api/admin/products", Product.ToDto());
        Shell.Toast($"{Product.Name} kaydedildi.");
        Products.Clear();
        foreach (var p in await Api.GetAsync<List<AdminProduct>>("/api/admin/products")) Products.Add(p);
        OnPropertyChanged(nameof(FilteredProducts));
        RefreshProductOptions();
        SelectedProduct = Products.FirstOrDefault(p => p.Id == id);
    });

    [RelayCommand]
    private async Task DeleteProductAsync()
    {
        if (Product is not { } editor) return;
        if (editor.Id == Guid.Empty) { Product = null; return; } // kaydedilmemiş yeni ürün
        if (!await Shell.ConfirmAsync("Silme Onayı", $"\"{editor.Name}\" ürünü silinsin mi?\n\nSadece bir süreliğine satıştan kaldırmak için \"Tükendi\" veya \"Aktif\" kutusunu kullanın.")) return;
        await Shell.RunAsync(async () =>
        {
            var result = await Api.DeleteAsync<MessageDto>($"/api/admin/products/{editor.Id}");
            var item = Products.FirstOrDefault(p => p.Id == editor.Id);
            if (item is not null) Products.Remove(item);
            SelectedProduct = null;
            Product = null;
            OnPropertyChanged(nameof(FilteredProducts));
            RefreshProductOptions(); // silinen ürün paket / seçenek listelerinden de kalksın
            Shell.Toast(result.Message);
        });
    }

    // ── Seçenek grupları ──────────────────────────────────────────

    [RelayCommand]
    private void AddModifierGroup()
    {
        var g = new ModifierGroupRow { Name = "Yeni grup" };
        ModifierGroups.Add(g);
        SelectedModifierGroup = g;
    }

    [RelayCommand]
    private void AddModifier()
    {
        if (SelectedModifierGroup is not { } g) return;
        g.Modifiers.Add(new ModifierRow { Name = "Yeni seçenek", SortOrder = g.Modifiers.Count });
        g.IsDirty = true;
    }

    [RelayCommand]
    private Task SaveModifierGroupAsync() => Shell.RunAsync(async () =>
    {
        if (SelectedModifierGroup is not { } g) return;
        g.Id = await Api.PostAsync<Guid>("/api/admin/modifier-groups", g.ToDto());
        var fresh = await Api.GetAsync<List<AdminModifierGroup>>("/api/admin/modifier-groups");
        Fill(ModifierGroups, fresh, ModifierGroupRow.From);
        SelectedModifierGroup = ModifierGroups.FirstOrDefault(x => x.Id == g.Id);
        RefreshProductGroupOptions();
        Shell.Toast("Seçenek grubu kaydedildi.");
    });

    [RelayCommand]
    private void RemoveModifier(ModifierRow row)
    {
        if (SelectedModifierGroup is not { } g) return;
        g.Modifiers.Remove(row);
        g.IsDirty = true;
        Shell.Toast("Seçenek listeden çıkarıldı. Kalıcı olması için \"Grubu Kaydet\"e basın.");
    }

    [RelayCommand]
    private async Task DeleteModifierGroupAsync()
    {
        if (SelectedModifierGroup is not { } g) return;
        if (await DeleteRowAsync(ModifierGroups, g, "/api/admin/modifier-groups", $"\"{g.Name}\" seçenek grubu"))
        {
            SelectedModifierGroup = ModifierGroups.FirstOrDefault();
            RefreshProductGroupOptions();
        }
    }

    /// <summary>Açık ürün düzenleyicisindeki seçenek grubu kutucuklarını güncel gruplarla yeniler (işaretler korunur).</summary>
    private void RefreshProductGroupOptions()
    {
        if (Product is not { } editor) return;
        var selected = editor.ModifierGroups.Where(o => o.IsChecked).Select(o => Guid.Parse(o.Key)).ToList();
        editor.ModifierGroups.Clear();
        AddGroupOptions(editor, selected);
    }

    // ── Salon ve masalar ──────────────────────────────────────────

    [RelayCommand] private void AddArea() => Areas.Add(new AreaRow { Name = "Yeni Salon", SortOrder = Areas.Count });
    [RelayCommand] private Task SaveAreasAsync() => Shell.RunAsync(() => SaveRowsAsync(Areas, "/api/admin/areas", r => r.ToDto()));

    [RelayCommand]
    private async Task DeleteAreaAsync(AreaRow row)
    {
        var count = Tables.Count(t => t.AreaId == row.Id);
        var what = count > 0 ? $"\"{row.Name}\" salonu ve içindeki {count} masa" : $"\"{row.Name}\" salonu";
        if (!await DeleteRowAsync(Areas, row, "/api/admin/areas", what)) return;
        foreach (var t in Tables.Where(t => t.AreaId == row.Id).ToList()) Tables.Remove(t);
        if (SelectedArea == row || SelectedArea is null) SelectedArea = Areas.FirstOrDefault();
        OnPropertyChanged(nameof(AreaTables));
    }

    [RelayCommand]
    private void AddTable()
    {
        if (SelectedArea is not { } a || a.Id == Guid.Empty) { Shell.Toast("Önce salonu seçip kaydedin.", isError: true); return; }
        // Salondaki ilk boş numara (silinen "5" varsa 5 tekrar verilir)
        var names = AreaTables.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var n = 1;
        while (names.Contains(n.ToString())) n++;
        Tables.Add(new TableRow { AreaId = a.Id, Name = n.ToString() });
        OnPropertyChanged(nameof(AreaTables));
    }

    [RelayCommand]
    private async Task DeleteTableAsync(TableRow row)
    {
        if (await DeleteRowAsync(Tables, row, "/api/admin/tables", $"Masa {row.Name}")) OnPropertyChanged(nameof(AreaTables));
    }

    [RelayCommand]
    private Task AddTablesBulkAsync() => Shell.RunAsync(async () =>
    {
        if (SelectedArea is not { } a || a.Id == Guid.Empty) { Shell.Toast("Önce salonu seçip kaydedin.", isError: true); return; }
        var count = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Toplu Masa Ekle", $"{a.Name} salonuna kaç masa eklensin?", 10, false));
        if (count is not { } c || c < 1) return;
        var prefix = await Shell.ShowAsync<string>(new TextDialogViewModel("Masa adı ön eki", "Örn. \"B\" → B1, B2... (boş bırakılabilir)", ["", "B", "T", "S"], required: false));
        if (prefix is null) return;
        await Api.PostAsync($"/api/admin/areas/{a.Id}/tables/bulk?count={(int)c}&prefix={Uri.EscapeDataString(prefix)}");
        Fill(Tables, await Api.GetAsync<List<AdminTable>>("/api/admin/tables"), TableRow.From);
        OnPropertyChanged(nameof(AreaTables));
        Shell.Toast($"{(int)c} masa eklendi.");
    });

    [RelayCommand]
    private Task SaveTablesAsync() => Shell.RunAsync(async () =>
    {
        await SaveRowsAsync(Tables, "/api/admin/tables", r => r.ToDto());
        OnPropertyChanged(nameof(AreaTables));
    });

    // ── Personel ve roller ────────────────────────────────────────

    /// <summary>Personel seçilince sağdaki yetki paneli o kişinin rolünü gösterir (yetkiler kişiye değil role bağlıdır).</summary>
    partial void OnSelectedUserChanged(UserRow? oldValue, UserRow? newValue)
    {
        if (oldValue is not null) oldValue.PropertyChanged -= SelectedUserPropertyChanged;
        if (newValue is not null) newValue.PropertyChanged += SelectedUserPropertyChanged;
        ShowRoleOf(newValue);
    }

    private void SelectedUserPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UserRow.RoleId)) ShowRoleOf(sender as UserRow);
    }

    private void ShowRoleOf(UserRow? user)
    {
        if (user is not null && Roles.FirstOrDefault(r => r.Id == user.RoleId) is { } role) SelectedRole = role;
        OnPropertyChanged(nameof(RoleUsersText));
    }

    partial void OnSelectedRoleChanged(RoleRow? value) => OnPropertyChanged(nameof(RoleUsersText));

    /// <summary>Seçili roldeki personel: yetki değişikliğinin kimleri etkileyeceği görünsün.</summary>
    public string RoleUsersText => SelectedRole is not { } role ? ""
        : Users.Where(u => u.RoleId == role.Id).Select(u => u.FullName).ToList() is { Count: > 0 } names
            ? $"Bu roldeki personel: {string.Join(", ", names)}. Yetki değişikliği hepsine uygulanır."
            : "Bu rolde personel yok.";

    [RelayCommand]
    private void AddUser()
    {
        if (RoleOptions.Count == 0) return;
        Users.Add(new UserRow { FullName = "Yeni Personel", Username = $"personel{Users.Count + 1}", RoleId = Roles.FirstOrDefault(r => r.Name == "Garson")?.Id ?? RoleOptions[0].Value });
    }

    [RelayCommand]
    private Task SaveUsersAsync() => Shell.RunAsync(async () =>
    {
        await SaveRowsAsync(Users, "/api/admin/users", r => r.ToDto());
        foreach (var u in Users) u.NewPin = "";
        foreach (var u in Users) u.MarkClean();
    });

    [RelayCommand]
    private void AddRole()
    {
        var r = RoleRow.From(new AdminRole(Guid.Empty, "Yeni Rol", [Permissions.TakeOrder]));
        r.IsDirty = true;
        Roles.Add(r);
        SelectedRole = r;
    }

    [RelayCommand] private Task SaveRolesAsync() => Shell.RunAsync(() => SaveRowsAsync(Roles, "/api/admin/roles", r => r.ToDto()));

    [RelayCommand] private Task DeleteUserAsync(UserRow row) => DeleteRowAsync(Users, row, "/api/admin/users", row.FullName);

    [RelayCommand]
    private async Task DeleteRoleAsync()
    {
        if (SelectedRole is not { } r) return;
        if (await DeleteRowAsync(Roles, r, "/api/admin/roles", $"\"{r.Name}\" rolü")) SelectedRole = Roles.FirstOrDefault();
    }

    // ── Yazıcı, hazırlama yeri, cihaz ─────────────────────────────

    [RelayCommand] private void AddPrinter() => Printers.Add(new PrinterRow { Name = "Mutfak Yazıcısı", Address = "192.168.1.100" });
    [RelayCommand] private Task SavePrintersAsync() => Shell.RunAsync(() => SaveRowsAsync(Printers, "/api/admin/printers", r => r.ToDto()));
    [RelayCommand] private Task DeletePrinterAsync(PrinterRow row) => DeleteRowAsync(Printers, row, "/api/admin/printers", $"\"{row.Name}\" yazıcısı");
    [RelayCommand] private Task DeleteStationAsync(StationRow row) => DeleteRowAsync(Stations, row, "/api/admin/stations", $"\"{row.Name}\" hazırlama yeri");
    [RelayCommand] private Task DeleteTerminalAsync(TerminalRow row) => DeleteRowAsync(Terminals, row, "/api/admin/terminals", $"{row.Name} cihazı");
    [RelayCommand] private Task DeletePaymentMethodAsync(PaymentMethodRow row) => DeleteRowAsync(PaymentMethods, row, "/api/admin/payment-methods", $"\"{row.Name}\" ödeme tipi");
    [RelayCommand] private Task DeletePriceListAsync(PriceListRow row) => DeleteRowAsync(PriceLists, row, "/api/admin/price-lists", $"\"{row.Name}\" fiyat listesi");

    [RelayCommand]
    private Task TestPrinterAsync(PrinterRow row) => Shell.RunAsync(async () =>
    {
        if (row.IsDirty || row.Id == Guid.Empty) { Shell.Toast("Önce yazıcıyı kaydedin.", isError: true); return; }
        await Api.PostAsync($"/api/admin/printers/{row.Id}/test");
        Shell.Toast($"{row.Name}: test sayfası gönderildi.");
    });

    [RelayCommand] private void AddStation() => Stations.Add(new StationRow { Name = "Tatlı" });
    [RelayCommand] private Task SaveStationsAsync() => Shell.RunAsync(() => SaveRowsAsync(Stations, "/api/admin/stations", r => r.ToDto()));

    [RelayCommand]
    private Task SaveTerminalsAsync() => Shell.RunAsync(async () =>
    {
        var dirty = Terminals.Where(t => t.IsDirty).ToList();
        foreach (var t in dirty) { await Api.PostAsync("/api/admin/terminals", t.ToDto()); t.MarkClean(); }
        Shell.Toast(dirty.Count == 0 ? "Değişiklik yok." : $"{dirty.Count} cihaz kaydedildi.");
    });

    // ── Ödeme tipleri ve fiyat listeleri ─────────────────────────

    [RelayCommand] private void AddPaymentMethod() => PaymentMethods.Add(new PaymentMethodRow { Name = "Yeni ödeme tipi", Kind = PaymentKindDto.Other, SortOrder = PaymentMethods.Count });
    [RelayCommand] private Task SavePaymentMethodsAsync() => Shell.RunAsync(() => SaveRowsAsync(PaymentMethods, "/api/admin/payment-methods", r => r.ToDto()));
    [RelayCommand] private void AddPriceList() => PriceLists.Add(new PriceListRow { Name = "Paket Fiyatları" });
    [RelayCommand] private Task SavePriceListsAsync() => Shell.RunAsync(async () =>
    {
        await SaveRowsAsync(PriceLists, "/api/admin/price-lists", r => r.ToDto());
        Fill(PriceLists, await Api.GetAsync<List<AdminPriceList>>("/api/admin/price-lists"), PriceListRow.From);
        RebuildOptions();
    });

    // ── Ayarlar, yedek, demo, basılamayan fişler ─────────────────

    private static readonly (string Key, string Label, string? Hint)[] SettingFields =
    [
        (SettingKeys.RestaurantName, "Restoran adı", "Fişlerde ve ekranlarda görünür"),
        (SettingKeys.ReceiptHeader, "Fiş başlığı", "Adres, telefon (birden çok satır olabilir)"),
        (SettingKeys.ReceiptFooter, "Fiş altı", null),
        (SettingKeys.ServiceChargePercent, "Servis ücreti (%)", "0 = yok. Sadece masaya serviste uygulanır"),
        (SettingKeys.CoverChargePerGuest, "Kuver (kişi başı ₺)", "0 = yok"),
        (SettingKeys.PrinterCodeTable, "Yazıcı karakter tablosu", "Türkçe harfler bozuksa 13 yerine 12 veya 61 deneyin"),
        (SettingKeys.BackupFolder, "Yedek klasörü", "Mümkünse başka bir disk veya USB bellek"),
        (SettingKeys.BackupTime, "Yedekleme saati", "SS:dd, örn. 04:00"),
        (SettingKeys.BackupKeepDays, "Yedek saklama (gün)", null),
        (SettingKeys.PgDumpPath, "pg_dump yolu", "Boşsa kurulum klasöründe aranır"),
        (SettingKeys.BackupCopyFolder, "Yedeğin ikinci kopyası", "USB bellek veya ikinci disk (örn. E:\\HanciYedek). Yedek parolası varsa şifreli kopyalanır. Boşsa kopyalanmaz"),
        (SettingKeys.OpenDrawerOnCash, "Nakitte çekmeceyi aç", "1 = nakit ödeme alınınca fiş yazıcısına bağlı para çekmecesi açılır, 0 = kapalı"),
        (SettingKeys.LoyaltyPercent, "Sadakat puanı (%)", "Harcamanın yüzde kaçı puan olur (1 puan = 1 ₺). 0 = kapalı"),
        (SettingKeys.StaffBonusPercent, "Personel primi (%)", "Garsonun satışının yüzdesi; personel raporunda hesaplanır. 0 = yok"),
        (SettingKeys.CallerIdKey, "Caller ID anahtarı", "Santral/cihaz bildirimi için en az 12 karakterlik gizli anahtar. Boşsa dışarıdan arama bildirimi alınmaz"),
    ];

    private async Task LoadSettingsAsync()
    {
        var values = (await Api.GetAsync<SettingsDto>("/api/admin/settings")).Values;
        Settings.Clear();
        foreach (var (key, label, hint) in SettingFields) Settings.Add(new SettingRow(key, label, values.GetValueOrDefault(key, ""), hint));

        FailedTickets.Clear();
        foreach (var t in await Api.GetAsync<List<FailedTicket>>("/api/admin/failed-tickets")) FailedTickets.Add(t);

        await LoadBackupAsync();
    }

    private async Task LoadBackupAsync()
    {
        var backup = await Api.GetAsync<BackupStatusDto>("/api/admin/backup");
        BackupHasError = backup.LastError is not null || backup.CopyError is not null
            || backup.Last is null || DateTimeOffset.Now - backup.Last.At > TimeSpan.FromDays(2);
        BackupStatus = backup.LastError is { } err ? $"Son yedekleme HATALI: {err}"
            : backup.Last is { } b ? $"Son yedek: {b.At.ToLocalTime():dd.MM.yyyy HH:mm} ({b.SizeBytes / 1024.0 / 1024.0:N1} MB) · Klasör: {backup.Folder}"
            : $"Henüz yedek yok. Klasör: {backup.Folder}";
        if (backup.Last is { } last && DateTimeOffset.Now - last.At > TimeSpan.FromDays(2) && backup.LastError is null)
            BackupStatus += $"\n⚠ Son yedek {(int)(DateTimeOffset.Now - last.At).TotalDays} gün önce alınmış. Ana PC gece kapalı kalıyorsa \"Şimdi Yedekle\"ye basın.";
        BackupCopyStatus = backup.CopyFolder is null ? "İkinci kopya kapalı (aşağıdaki ayarlardan USB / ikinci disk klasörü girin)."
            : backup.CopyError is { } ce ? $"İkinci kopya HATALI ({backup.CopyFolder}): {ce}"
            : backup.LastCopyAt is { } at ? $"İkinci kopya: {backup.CopyFolder} · son kopya {at.ToLocalTime():dd.MM.yyyy HH:mm}"
            : $"İkinci kopya: {backup.CopyFolder} (sonraki yedekte kopyalanacak)";
        BackupFiles.Clear();
        foreach (var f in backup.Recent) BackupFiles.Add(f);
    }

    [RelayCommand]
    private Task SaveSettingsAsync() => Shell.RunAsync(async () =>
    {
        await Api.PostAsync("/api/admin/settings", new SettingsDto(Settings.ToDictionary(s => s.Key, s => s.Value.Trim())));
        Session.RestaurantName = Settings.First(s => s.Key == SettingKeys.RestaurantName).Value;
        Shell.Toast("Ayarlar kaydedildi.");
    });

    [RelayCommand]
    private Task BackupNowAsync() => Shell.RunAsync(async () =>
    {
        var result = await Api.PostAsync<BackupResultDto>("/api/admin/backup");
        await LoadBackupAsync();
        Shell.Toast($"Yedek alındı: {System.IO.Path.GetFileName(result.File)}");
    });

    [RelayCommand]
    private Task LoadDemoAsync() => Shell.RunAsync(async () =>
    {
        if (!await Shell.ConfirmAsync("Demo Restoran", "Örnek menü, salonlar ve personel yüklensin mi? (Sadece boş sisteme yüklenir.)\n\nDemo PIN'leri: Ali 1111, Ayşe 2222, Mehmet 3333")) return;
        await Api.PostAsync("/api/admin/demo");
        Shell.Toast("Demo restoran yüklendi.");
        await ReloadAllAsync();
    });

    [RelayCommand]
    private Task ReprintAsync(FailedTicket t) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/admin/tickets/{t.Id}/reprint");
        FailedTickets.Remove(t);
        Shell.Toast("Fiş tekrar kuyruğa alındı.");
    });

    [RelayCommand]
    private Task DismissTicketAsync(FailedTicket t) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/admin/tickets/{t.Id}/dismiss");
        FailedTickets.Remove(t);
    });

    [RelayCommand]
    private async Task BackAsync()
    {
        IEnumerable<EditableRow> all = [.. Categories, .. ModifierGroups, .. Areas, .. Tables, .. Users, .. Roles, .. Printers, .. Stations, .. Terminals, .. PaymentMethods, .. PriceLists, .. Customers];
        if (all.Any(r => r.IsDirty) && !await Shell.ConfirmAsync("Kaydedilmemiş değişiklikler", "Kaydedilmemiş değişiklikler var. Çıkılsın mı?")) return;
        Session.Menu = null; // menü değiştiyse yeniden yüklensin
        await Shell.GoHomeAsync();
    }
}
