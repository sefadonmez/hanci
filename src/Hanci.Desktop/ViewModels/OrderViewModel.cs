using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>
/// Sipariş ekranı. Ürüne dokunulduğunda kalem hemen sunucuya "bekliyor" olarak yazılır (bilgisayar kapansa da kaybolmaz),
/// "Gönder" ile mutfağa/bara gider.
/// </summary>
public sealed partial class OrderViewModel(ShellViewModel shell, Guid checkId) : PageViewModel(shell)
{
    private static readonly string[] CancelReasons = ["Müşteri vazgeçti", "Yanlış sipariş", "Geç geldi", "Ürün bozuk / iade", "Mutfakta hazırlanamadı"];
    private static readonly string[] ComplimentaryReasons = ["Müdavim", "Şikâyet telafisi", "Personel", "Promosyon", "Bekleme özrü"];

    public ObservableCollection<CheckItemDto> Items { get; } = [];
    public ObservableCollection<CategoryDto> Categories { get; } = [];
    public ObservableCollection<ProductDto> Products { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Header), nameof(HasPending), nameof(CanPay), nameof(HasCustomerPanel),
        nameof(IsDelivery), nameof(CustomerLine), nameof(AddressLine), nameof(PaymentLine), nameof(DispatchText), nameof(CanAttachCustomer))]
    public partial CheckDto? Check { get; set; }

    [ObservableProperty] public partial CheckItemDto? SelectedItem { get; set; }
    [ObservableProperty] public partial CategoryDto? SelectedCategory { get; set; }
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial bool SoldOutMode { get; set; }

    private MenuDto? _menu;

    public string Header => Check is null ? "" : Check.TableName is { } t
        ? $"Masa {t}  ·  #{Check.CheckNo}  ·  {Check.GuestCount} kişi  ·  {Check.WaiterName}"
        : $"{(Check.OrderType == OrderTypeDto.Delivery ? "Paket Servis" : "Gel-Al")}  ·  #{Check.CheckNo}";
    public bool HasPending => Check?.Items.Any(i => i.Status == CheckItemStatusDto.Pending) == true;
    public bool CanPay => Session.Can(Permissions.TakePayment);

    // ── Paket / gel-al müşteri şeridi ─────────────────────────────
    public bool HasCustomerPanel => Check is { TableId: null } || Check?.Delivery?.CustomerId is not null;
    /// <summary>Masadaki hesaba müşteri bağlanabilir (puan kazanma / veresiye için).</summary>
    public bool CanAttachCustomer => Check is { TableId: not null } && Check.Delivery?.CustomerId is null;
    public bool IsDelivery => Check?.OrderType == OrderTypeDto.Delivery;
    public string CustomerLine => Check?.Delivery is { } d && (d.Name ?? d.Phone) is not null
        ? $"👤 {d.Name}{(d.Phone is { } p ? "  ·  ☎ " + FormatPhone(p) : "")}{(d.CustomerOrderCount > 1 ? $"  ·  {d.CustomerOrderCount}. sipariş" : "")}"
          + (d.LoyaltyPoints > 0 ? $"  ·  ⭐ {d.LoyaltyPoints:N2} puan" : "") + (d.AccountBalance > 0 ? $"  ·  borç {d.AccountBalance:N2} ₺" : "")
        : "Müşteri bilgisi yok (dokunun)";
    public string? AddressLine => Check?.Delivery is { Address: { } a } d ? "📍 " + a + (d.Directions is { } dir ? "  (" + dir + ")" : "") : null;
    public string? PaymentLine => Check?.Delivery is { } d && IsDelivery
        ? $"Ödeme: {d.PaymentMethodName ?? "belirtilmedi"}{(d.ChangeFor is { } c ? $"  ·  {c:N0} ₺'den para üstü" : "")}"
          + (d.DispatchedAt is { } at ? $"  ·  🛵 {at.ToLocalTime():HH:mm}'de yola çıktı{(d.CourierName is { } n ? " (" + n + ")" : "")}" : "")
        : null;
    public string DispatchText => Check?.Delivery?.DispatchedAt is null ? "🛵  Yola Çıktı" : "↩  Yolda (geri al)";

    private static string FormatPhone(string p) => p.Length == 10 ? $"0{p[..3]} {p[3..6]} {p[6..8]} {p[8..]}" : p;

    [RelayCommand]
    private async Task EditCustomerAsync()
    {
        if (Check is null) return;
        if (await OrderStarter.EditAsync(Shell, Check) is { } updated) Apply(updated);
    }

    [RelayCommand]
    private Task DispatchAsync() => Shell.RunAsync(async () =>
    {
        if (Check is null) return;
        if (Check.Delivery?.DispatchedAt is not null)
        {
            if (!await Shell.ConfirmAsync("Yolda", "Paket \"yolda\" işareti kaldırılsın mı?")) return;
            Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/dispatch", new DispatchRequest(null)));
            return;
        }
        var staff = await Api.GetAsync<List<StaffTile>>("/api/staff");
        var choices = staff.Select(s => new Choice(s.FullName, (object)s.Id, s.RoleName))
            .Prepend(new Choice("Kurye seçmeden", Guid.Empty, "sadece saat kaydedilir")).ToList();
        if (await Shell.ShowAsync<Guid?>(new ChoiceDialogViewModel("Paketi kim götürüyor?", choices)) is not { } courier) return;
        Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/dispatch", new DispatchRequest(courier == Guid.Empty ? null : courier)));
        Shell.Toast("Paket yola çıktı.");
    });

    public override async Task OnShownAsync()
    {
        Session.Hub.CheckChanged += OnCheckChanged;
        Session.Hub.MenuChanged += OnMenuChanged;
        await Task.WhenAll(ReloadAsync(), LoadMenuAsync(false));
    }

    public override void OnHidden()
    {
        Session.Hub.CheckChanged -= OnCheckChanged;
        Session.Hub.MenuChanged -= OnMenuChanged;
    }

    private void OnCheckChanged(Guid id)
    {
        if (id == checkId) ShellViewModel.OnUi(async () => { try { await ReloadAsync(); } catch (Services.ApiException) { } });
    }

    private void OnMenuChanged() => ShellViewModel.OnUi(async () => { try { await LoadMenuAsync(true); } catch (Services.ApiException) { } });

    private async Task ReloadAsync() => Apply(await Api.GetAsync<CheckDto>($"/api/checks/{checkId}"));

    private void Apply(CheckDto check)
    {
        var selectedId = SelectedItem?.Id;
        Check = check;
        Items.Clear();
        foreach (var i in check.Items) Items.Add(i);
        SelectedItem = Items.FirstOrDefault(i => i.Id == selectedId);

        if (check.Status != CheckStatusDto.Open)
        {
            Shell.Toast(check.Status == CheckStatusDto.Paid ? "Hesap kapandı." : "Adisyon kapatıldı.");
            _ = Shell.NavigateAsync(new FloorViewModel(Shell));
        }
    }

    // ── Menü ──────────────────────────────────────────────────────

    private async Task LoadMenuAsync(bool refresh)
    {
        _menu = await Session.GetMenuAsync(refresh);
        var selectedId = SelectedCategory?.Id;
        Categories.Clear();
        foreach (var c in _menu.Categories) Categories.Add(c);
        SelectedCategory = Categories.FirstOrDefault(c => c.Id == selectedId) ?? Categories.FirstOrDefault();
        FilterProducts();
    }

    partial void OnSelectedCategoryChanged(CategoryDto? value) => FilterProducts();
    partial void OnSearchChanged(string value) => FilterProducts();

    private void FilterProducts()
    {
        Products.Clear();
        if (_menu is null) return;
        IEnumerable<ProductDto> list = _menu.Products;
        if (Search.Trim() is { Length: > 0 } q)
        {
            var tr = CultureInfo.GetCultureInfo("tr-TR");
            list = list.Where(p => tr.CompareInfo.IndexOf(p.Name, q, CompareOptions.IgnoreCase) >= 0);
        }
        else if (SelectedCategory is { } c)
        {
            var ids = DescendantIds(c.Id);
            list = list.Where(p => ids.Contains(p.CategoryId));
        }
        foreach (var p in list) Products.Add(p);
    }

    private HashSet<Guid> DescendantIds(Guid root)
    {
        var result = new HashSet<Guid> { root };
        bool added;
        do
        {
            added = false;
            foreach (var c in _menu!.Categories)
                if (c.ParentId is { } p && result.Contains(p) && result.Add(c.Id)) added = true;
        } while (added);
        return result;
    }

    [RelayCommand] private void SelectCategory(CategoryDto c) { Search = ""; SelectedCategory = c; }

    [RelayCommand]
    private Task AddProductAsync(ProductDto product) => Shell.RunAsync(async () =>
    {
        if (Check is null || _menu is null) return;
        if (SoldOutMode)
        {
            await Api.PostAsync($"/api/products/{product.Id}/sold-out?value={(!product.IsSoldOut).ToString().ToLowerInvariant()}");
            Shell.Toast(product.IsSoldOut ? $"{product.Name} tekrar satışta." : $"{product.Name} tükendi olarak işaretlendi.");
            return;
        }
        if (product.IsSoldOut) { Shell.Toast($"{product.Name} tükendi.", isError: true); return; }

        NewItem? item;
        var groups = _menu.ModifierGroups.Where(g => product.ModifierGroupIds.Contains(g.Id)).ToList();
        if (product.Portions.Count == 1 && groups.Count == 0)
        {
            item = new NewItem(product.Id, product.Portions[0].Id, 1, [], null);
        }
        else
        {
            groups = product.ModifierGroupIds.Select(id => groups.FirstOrDefault(g => g.Id == id)).OfType<ModifierGroupDto>().ToList();
            item = await Shell.ShowAsync<NewItem>(new ProductOptionsDialogViewModel(product, groups, Check.PriceListId, _menu.DefaultPriceListId));
            if (item is null) return;
        }
        Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/items", new AddItemsRequest([item], false)));
        SelectedItem = Items.LastOrDefault();
    });

    // ── Kalem işlemleri ───────────────────────────────────────────

    [RelayCommand]
    private Task ChangeQuantityAsync(string delta) => Shell.RunAsync(async () =>
    {
        if (SelectedItem is not { Status: CheckItemStatusDto.Pending } item)
        {
            Shell.Toast("Sadece gönderilmemiş (sarı) ürünlerin adedi değiştirilebilir.", isError: true);
            return;
        }
        var newQty = item.Quantity + decimal.Parse(delta, CultureInfo.InvariantCulture);
        if (newQty <= 0)
        {
            Apply(await Api.DeleteAsync<CheckDto>($"/api/checks/{checkId}/items/{item.Id}"));
            return;
        }
        Apply(await Api.PutAsync<CheckDto>($"/api/checks/{checkId}/items/{item.Id}/quantity?value={newQty.ToString(CultureInfo.InvariantCulture)}", null));
    });

    [RelayCommand]
    private Task RemoveAsync() => Shell.RunAsync(async () =>
    {
        if (SelectedItem is not { } item) return;
        if (item.Status == CheckItemStatusDto.Pending)
            Apply(await Api.DeleteAsync<CheckDto>($"/api/checks/{checkId}/items/{item.Id}"));
        else
            await CancelItemsAsync();
    });

    [RelayCommand]
    private Task SendAsync() => Shell.RunAsync(async () =>
    {
        if (!HasPending) { Shell.Toast("Gönderilecek yeni ürün yok."); return; }
        Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/send"));
        Shell.Toast("Sipariş gönderildi.");
        await Shell.NavigateAsync(new FloorViewModel(Shell));
    });

    private IEnumerable<SelectableItem> Selectable(Func<CheckItemDto, bool> filter) =>
        Items.Where(i => i.Status != CheckItemStatusDto.Cancelled && !i.IsComplimentary && filter(i) && i.Quantity - i.PaidQuantity > 0)
            .Select(i => new SelectableItem(i.Id, Describe(i), i.Quantity - i.PaidQuantity, i.Quantity == 0 ? 0 : i.LineTotal / i.Quantity)
            { Selected = i.Id == SelectedItem?.Id ? i.Quantity - i.PaidQuantity : 0 });

    private static string Describe(CheckItemDto i) =>
        (i.PortionName is "Normal" ? i.ProductName : $"{i.ProductName} ({i.PortionName})")
        + (i.Modifiers.Count > 0 ? " · " + string.Join(", ", i.Modifiers) : "");

    [RelayCommand]
    private async Task CancelItemsAsync()
    {
        var selection = await Shell.ShowAsync<ItemSelection>(new ItemSelectDialogViewModel(
            "Ürün İptali", "İptal Et", Selectable(i => i.Status == CheckItemStatusDto.Sent), needsReason: true, CancelReasons));
        if (selection is null) return;
        await Shell.RunWithApprovalAsync(async pin =>
            Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/cancel-items", new CancelItemsRequest(selection.Items, selection.Reason, pin))));
    }

    [RelayCommand]
    private async Task ComplimentaryAsync()
    {
        var selection = await Shell.ShowAsync<ItemSelection>(new ItemSelectDialogViewModel(
            "İkram", "İkram Et", Selectable(_ => true), needsReason: true, ComplimentaryReasons));
        if (selection is null) return;
        await Shell.RunWithApprovalAsync(async pin =>
            Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/complimentary", new ComplimentaryRequest(selection.Items, selection.Reason, pin))));
    }

    [RelayCommand]
    private async Task DiscountAsync()
    {
        var type = await Shell.ShowAsync<DiscountTypeDto?>(new ChoiceDialogViewModel("İndirim", [
            new Choice("Yüzde (%)", DiscountTypeDto.Percent), new Choice("Tutar (₺)", DiscountTypeDto.Amount)]));
        if (type is not { } t) return;
        var value = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("İndirim",
            t == DiscountTypeDto.Percent ? "İndirim yüzdesi" : "İndirim tutarı (₺)", null, true,
            t == DiscountTypeDto.Percent ? [5, 10, 15, 20, 25, 50] : null));
        if (value is not { } v || v <= 0) return;
        var reason = await Shell.ShowAsync<string>(new TextDialogViewModel("İndirim", "Sebep (isteğe bağlı)", ["Müdavim", "Personel", "Kampanya", "Öğrenci"], required: false));
        if (reason is null) return;
        await Shell.RunWithApprovalAsync(async pin =>
            Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/discounts", new DiscountRequest(t, v, reason, pin))));
    }

    [RelayCommand]
    private async Task RemoveDiscountAsync(DiscountDto discount)
    {
        if (!await Shell.ConfirmAsync("İndirim", "Bu indirim kaldırılsın mı?")) return;
        await Shell.RunWithApprovalAsync(async pin =>
            Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/discounts/{discount.Id}/remove", new ApprovalRequest(null, pin))));
    }

    [RelayCommand]
    private async Task EditInfoAsync()
    {
        if (Check is null) return;
        if (Check.TableId is null)
        {
            // Paket / gel-al: kişi sayısı sorulmaz, sadece not
            var orderNote = await Shell.ShowAsync<string>(new TextDialogViewModel("Sipariş Notu", "Mutfak fişine de yazılır (isteğe bağlı)",
                ["Acele", "Zile basmayın", "Çatal-bıçak istemiyor", "Alerji var"], Check.Note, required: false));
            if (orderNote is null) return;
            await Shell.RunAsync(async () => Apply(await Api.PutAsync<CheckDto>($"/api/checks/{checkId}", new UpdateCheckRequest(Check.GuestCount, orderNote))));
            return;
        }
        var guests = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Kişi Sayısı", "Masada kaç kişi var?", Check.GuestCount, false, [1, 2, 3, 4, 5, 6, 8, 10]));
        if (guests is not { } g) return;
        var note = await Shell.ShowAsync<string>(new TextDialogViewModel("Masa Notu", "Mutfak fişine de yazılır (isteğe bağlı)",
            ["Doğum günü", "Acele", "Çocuklu", "Alerji var"], Check.Note, required: false));
        if (note is null) return;
        await Shell.RunAsync(async () => Apply(await Api.PutAsync<CheckDto>($"/api/checks/{checkId}", new UpdateCheckRequest((int)g, note))));
    }

    // ── Masa işlemleri ────────────────────────────────────────────

    private async Task<TableDto?> PickTableAsync(string title, Func<TableDto, bool> filter)
    {
        var floor = await Api.GetAsync<List<AreaDto>>("/api/floor");
        var choices = floor.SelectMany(a => a.Tables.Where(t => t.Id != Check?.TableId && filter(t))
            .Select(t => new Choice(t.Name, t, t.State == TableStateDto.Free ? "boş" : $"{t.OpenTotal:N2} ₺", a.Name))).ToList();
        if (choices.Count == 0) { await Shell.ShowMessageAsync(title, "Uygun masa yok."); return null; }
        return await Shell.ShowAsync<TableDto>(new ChoiceDialogViewModel(title, choices));
    }

    [RelayCommand]
    private Task MoveAsync() => Shell.RunAsync(async () =>
    {
        var target = await PickTableAsync("Masa Taşı: boş masa seçin", t => t.State == TableStateDto.Free);
        if (target is null) return;
        Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/move", new MoveTableRequest(target.Id)));
        Shell.Toast($"Masa {target.Name} masasına taşındı.");
    });

    [RelayCommand]
    private Task MergeAsync() => Shell.RunAsync(async () =>
    {
        var target = await PickTableAsync("Masa Birleştir: dolu masa seçin", t => t.State != TableStateDto.Free);
        if (target is null) return;
        if (!await Shell.ConfirmAsync("Masa Birleştir", $"Bu masadaki tüm ürünler {target.Name} masasına aktarılacak ve bu masa boşalacak. Onaylıyor musunuz?")) return;
        var merged = await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/merge", new MoveTableRequest(target.Id));
        Shell.Toast($"Masalar birleştirildi: {target.Name}");
        await Shell.NavigateAsync(new OrderViewModel(Shell, merged.Id));
    });

    [RelayCommand]
    private Task TransferAsync() => Shell.RunAsync(async () =>
    {
        var selection = await Shell.ShowAsync<ItemSelection>(new ItemSelectDialogViewModel(
            "Ürün Aktar: ürünleri seçin", "Devam", Selectable(i => i.Status == CheckItemStatusDto.Sent), needsReason: false));
        if (selection is null) return;
        var target = await PickTableAsync("Hangi masaya aktarılsın?", _ => true);
        if (target is null) return;
        Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/transfer", new TransferItemsRequest(selection.Items, target.Id)));
        Shell.Toast($"Ürünler {target.Name} masasına aktarıldı.");
    });

    // ── Hesap ─────────────────────────────────────────────────────

    [RelayCommand]
    private Task PrintBillAsync() => Shell.RunAsync(async () =>
    {
        if (HasPending) { await Shell.ShowMessageAsync("Hesap Fişi", "Önce gönderilmemiş ürünleri gönderin veya silin."); return; }
        Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/print-bill"));
        Shell.Toast("Hesap fişi yazdırıldı.");
    });

    [RelayCommand]
    private async Task PayAsync()
    {
        if (HasPending) { await Shell.ShowMessageAsync("Ödeme", "Önce gönderilmemiş ürünleri gönderin veya silin."); return; }
        await Shell.NavigateAsync(new PaymentViewModel(Shell, checkId));
    }

    [RelayCommand]
    private async Task BackAsync()
    {
        if (HasPending)
        {
            var send = await Shell.ShowAsync<string>(new ChoiceDialogViewModel("Gönderilmemiş ürünler var", [
                new Choice("Gönder ve çık", "send"), new Choice("Gönderme, beklesin", "keep"), new Choice("Vazgeç", "cancel")]));
            if (send is null or "cancel") return;
            if (send == "send" && !await Shell.RunAsync(async () => Apply(await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/send")))) return;
        }
        // Hiç ürün girilmemiş boş masayı kapat (yanlışlıkla açılan masa dolu görünmesin)
        if (Check is { } c && c.Items.Count == 0 && c.Payments.Count == 0)
            await Shell.RunAsync(() => Api.PostAsync<CheckDto>($"/api/checks/{checkId}/close"));
        await Shell.NavigateAsync(new FloorViewModel(Shell));
    }
}
