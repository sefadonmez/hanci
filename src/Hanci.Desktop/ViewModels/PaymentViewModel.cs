using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>
/// Ödeme ekranı: tutarı tuş takımıyla gir, ödeme tipine dokun. Karışık ödeme: önce 500 nakit, kalanı kart.
/// Hesap bölme: kişi başı eşit veya ürün bazlı.
/// </summary>
public sealed partial class PaymentViewModel(ShellViewModel shell, Guid checkId) : PageViewModel(shell), IKeypadTarget
{
    public void TypeKey(string key) => Key(key);
    public void EraseKey() => Backspace();
    public void Submit() { }

    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public ObservableCollection<AdminPaymentMethod> Methods { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Remaining), nameof(Header), nameof(Amount), nameof(Change), nameof(PlannedText))]
    public partial CheckDto? Check { get; set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Amount), nameof(Change))] public partial string AmountInput { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Change))] public partial decimal? Received { get; set; }
    [ObservableProperty] public partial string? SplitInfo { get; set; }

    /// <summary>Ürün bazlı bölmede seçilen kalemler (ödemeye bağlanır).</summary>
    private List<ItemQuantity>? _allocations;

    public decimal Remaining => Check?.Remaining ?? 0;
    /// <summary>Paket serviste müşterinin söylediği ödeme şekli.</summary>
    public string? PlannedText => Check?.Delivery is { PaymentMethodName: { } m } d
        ? $"Müşteri: {m}{(d.ChangeFor is { } c ? $" · {c:N0} ₺'den para üstü" : "")}" : null;
    public string Header => Check is null ? "" : Check.TableName is { } t ? $"Masa {t}  ·  #{Check.CheckNo}" : $"#{Check.CheckNo}";
    public decimal Amount => decimal.TryParse(AmountInput, NumberStyles.Number, Tr, out var v) ? v : Remaining;
    public decimal? Change => Received is { } r && r >= Amount ? r - Amount : null;
    public List<decimal> QuickCash { get; } = [50, 100, 200, 500, 1000];

    public override async Task OnShownAsync()
    {
        Session.Hub.CheckChanged += OnCheckChanged;
        Methods.Clear();
        foreach (var m in await Api.GetAsync<List<AdminPaymentMethod>>("/api/payment-methods")) Methods.Add(m);
        await ReloadAsync();
        // Paket: "500'den para üstü" dendiyse alınan tutar hazır gelsin
        if (Check?.Delivery?.ChangeFor is { } changeFor && Received is null && changeFor >= Remaining) Received = changeFor;
    }

    public override void OnHidden() => Session.Hub.CheckChanged -= OnCheckChanged;

    private void OnCheckChanged(Guid id)
    {
        if (id == checkId) ShellViewModel.OnUi(async () => { try { await ReloadAsync(); } catch (Services.ApiException) { } });
    }

    private async Task ReloadAsync() => Check = await Api.GetAsync<CheckDto>($"/api/checks/{checkId}");

    private void ResetInput()
    {
        AmountInput = "";
        Received = null;
        SplitInfo = null;
        _allocations = null;
    }

    // ── Tuş takımı ────────────────────────────────────────────────

    [RelayCommand]
    private void Key(string key)
    {
        _allocations = null; // elle tutar girilince ürün bazlı seçim iptal
        SplitInfo = null;
        if (key == "," && (AmountInput.Contains(',') || AmountInput.Length == 0)) return;
        if (AmountInput.Contains(',') && AmountInput.Split(',')[1].Length >= 2) return;
        if (AmountInput.Length >= 9) return;
        AmountInput += key;
    }

    [RelayCommand] private void Backspace() => AmountInput = AmountInput.Length > 0 ? AmountInput[..^1] : "";
    [RelayCommand] private void ClearInput() => ResetInput();
    [RelayCommand] private void FullAmount() => ResetInput();
    [RelayCommand] private void QuickReceived(decimal value) => Received = value;

    [RelayCommand]
    private async Task EnterReceivedAsync()
    {
        var value = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Müşteriden Alınan", "Alınan nakit (₺)", null, true, QuickCash));
        if (value is { } v) Received = v;
    }

    // ── Hesap bölme ───────────────────────────────────────────────

    [RelayCommand]
    private async Task SplitByGuestsAsync()
    {
        if (Check is null) return;
        var n = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Kişi Başı Böl", "Kaç kişiye bölünsün?", Check.GuestCount, false, [2, 3, 4, 5, 6]));
        if (n is not { } count || count < 2) return;
        // Kuruş artığı son kişiye kalır: kalan / kişi, yukarı yuvarlanmaz
        var share = Math.Floor(Remaining / count * 100) / 100;
        ResetInput();
        AmountInput = share.ToString("0.00", Tr);
        SplitInfo = $"{count} kişiye bölündü: kişi başı {share:N2} ₺";
    }

    [RelayCommand]
    private Task SplitByItemsAsync() => Shell.RunAsync(async () =>
    {
        if (Check is null) return;
        var items = Check.Items
            .Where(i => i.Status != CheckItemStatusDto.Cancelled && !i.IsComplimentary && i.Quantity - i.PaidQuantity > 0)
            .Select(i => new SelectableItem(i.Id,
                (i.PortionName is "Normal" ? i.ProductName : $"{i.ProductName} ({i.PortionName})"),
                i.Quantity - i.PaidQuantity, i.Quantity == 0 ? 0 : i.LineTotal / i.Quantity));
        var selection = await Shell.ShowAsync<ItemSelection>(new ItemSelectDialogViewModel("Ürün Bazlı Ödeme", "Tutarı Hesapla", items, needsReason: false));
        if (selection is null) return;

        var share = await Api.PostAsync<ShareResponse>($"/api/checks/{checkId}/share", new ShareRequest(selection.Items));
        ResetInput();
        AmountInput = share.Amount.ToString("0.00", Tr);
        _allocations = selection.Items;
        SplitInfo = $"{selection.Items.Count} kalem seçildi (indirim/servis payı dahil)";
    });

    // ── Ödeme ─────────────────────────────────────────────────────

    [RelayCommand]
    private Task PayAsync(AdminPaymentMethod method) => Shell.RunAsync(async () =>
    {
        if (Check is null) return;
        var amount = Math.Round(Amount, 2);
        if (amount <= 0) { Shell.Toast("Ödenecek tutar yok.", isError: true); return; }
        if (amount > Remaining) { await Shell.ShowMessageAsync("Ödeme", $"Tutar kalan hesaptan ({Remaining:N2} ₺) fazla. Para üstü için \"Alınan\" tutarı girin."); return; }

        decimal? received = method.Kind == PaymentKindDto.Cash ? Received : null;
        if (received is { } r && r < amount) { await Shell.ShowMessageAsync("Ödeme", "Alınan tutar, ödenecek tutardan az."); return; }

        var check = await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/payments", new PaymentRequest(method.Id, amount, received, _allocations));
        var change = received is { } rr ? rr - amount : 0;
        ResetInput();
        Check = check;

        if (check.Status == CheckStatusDto.Paid)
        {
            if (change > 0) await Shell.ShowMessageAsync("PARA ÜSTÜ", $"{change:N2} ₺");
            Shell.Toast("Hesap kapandı. Afiyet olsun!");
            await Shell.NavigateAsync(new FloorViewModel(Shell));
        }
        else
        {
            if (change > 0) await Shell.ShowMessageAsync("PARA ÜSTÜ", $"{change:N2} ₺");
            Shell.Toast($"{amount:N2} ₺ {method.Name} alındı. Kalan: {check.Remaining:N2} ₺");
        }
    });

    [RelayCommand]
    private async Task VoidPaymentAsync(PaymentDto payment)
    {
        if (payment.IsVoided) return;
        var reason = await Shell.ShowAsync<string>(new TextDialogViewModel("Ödeme İptali", $"{payment.MethodName} {payment.Amount:N2} ₺ iptal sebebi",
            ["Yanlış ödeme tipi", "Yanlış tutar", "Müşteri vazgeçti"]));
        if (reason is null) return;
        await Shell.RunWithApprovalAsync(async pin =>
            Check = await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/payments/{payment.Id}/void", new ApprovalRequest(reason, pin)));
    }

    [RelayCommand]
    private Task PrintBillAsync() => Shell.RunAsync(async () =>
    {
        Check = await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/print-bill");
        Shell.Toast("Hesap fişi yazdırıldı.");
    });

    /// <summary>Tamamı ikram edilmiş (0 ₺) hesabı kapatır.</summary>
    [RelayCommand]
    private Task CloseZeroAsync() => Shell.RunAsync(async () =>
    {
        var check = await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/close");
        if (check.Status != CheckStatusDto.Open) await Shell.NavigateAsync(new FloorViewModel(Shell));
    });

    [RelayCommand] private Task BackAsync() => Shell.NavigateAsync(new OrderViewModel(Shell, checkId));
}
