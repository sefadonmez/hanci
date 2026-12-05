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

    private List<AdminPaymentMethod> _allMethods = [];
    /// <summary>Ödeme düğmeleri. Veresiye ve puan sadece hesapta müşteri varsa görünür.</summary>
    public ObservableCollection<PayOption> Methods { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Remaining), nameof(Header), nameof(Amount), nameof(Change), nameof(PlannedText), nameof(CustomerText), nameof(TipsText))]
    public partial CheckDto? Check { get; set; }

    partial void OnCheckChanged(CheckDto? value) => RebuildMethods();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Amount), nameof(Change))] public partial string AmountInput { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Change))] public partial decimal? Received { get; set; }
    /// <summary>Bahşiş: hesaba eklenmez; ödemeyle birlikte alınır, gün sonunda garsona göre raporlanır.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Change), nameof(TipText))] public partial decimal Tip { get; set; }
    public string TipText => Tip > 0 ? $"Bahşiş: {Tip:N2} ₺" : "Bahşiş yok";
    public string? TipsText => Check?.Payments.Where(p => !p.IsVoided).Sum(p => p.Tip) is > 0 and var t ? $"Alınan bahşiş: {t:N2} ₺" : null;
    public string? CustomerText => Check?.Delivery is { CustomerId: not null } d
        ? $"👤 {d.Name} · ⭐ {d.LoyaltyPoints:N2} puan" + (d.CreditLimit > 0 || d.AccountBalance > 0 ? $" · borç {d.AccountBalance:N2} / limit {d.CreditLimit:N2} ₺" : "")
        : null;

    private void RebuildMethods()
    {
        var customer = Check?.Delivery is { CustomerId: not null } d ? d : null;
        Methods.Clear();
        foreach (var m in _allMethods)
        {
            switch (m.Kind)
            {
                case PaymentKindDto.OnAccount when customer is null:
                case PaymentKindDto.Loyalty when customer is null || customer.LoyaltyPoints <= 0:
                    continue;
                case PaymentKindDto.OnAccount:
                    Methods.Add(new PayOption(m, m.Name, customer.CreditLimit > 0
                        ? $"kalan limit {Math.Max(0, customer.CreditLimit - customer.AccountBalance):N2} ₺" : "limit tanımlı değil"));
                    break;
                case PaymentKindDto.Loyalty:
                    Methods.Add(new PayOption(m, m.Name, $"{customer.LoyaltyPoints:N2} puan"));
                    break;
                default:
                    Methods.Add(new PayOption(m, m.Name, null));
                    break;
            }
        }
    }
    [ObservableProperty] public partial string? SplitInfo { get; set; }

    /// <summary>Ürün bazlı bölmede seçilen kalemler (ödemeye bağlanır).</summary>
    private List<ItemQuantity>? _allocations;

    public decimal Remaining => Check?.Remaining ?? 0;
    /// <summary>Paket serviste müşterinin söylediği ödeme şekli.</summary>
    public string? PlannedText => Check?.Delivery is { PaymentMethodName: { } m } d
        ? $"Müşteri: {m}{(d.ChangeFor is { } c ? $" · {c:N0} ₺'den para üstü" : "")}" : null;
    public string Header => Check is null ? "" : Check.TableName is { } t ? $"Masa {t}  ·  #{Check.CheckNo}" : $"#{Check.CheckNo}";
    public decimal Amount => decimal.TryParse(AmountInput, NumberStyles.Number, Tr, out var v) ? v : Remaining;
    public decimal? Change => Received is { } r && r >= Amount + Tip ? r - Amount - Tip : null;
    public List<decimal> QuickCash { get; } = [50, 100, 200, 500, 1000];

    public override async Task OnShownAsync()
    {
        Session.Hub.CheckChanged += OnCheckChanged;
        _allMethods = await Api.GetAsync<List<AdminPaymentMethod>>("/api/payment-methods");
        await ReloadAsync();
        RebuildMethods();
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
        Tip = 0;
    }

    [RelayCommand]
    private async Task EnterTipAsync()
    {
        var value = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Bahşiş", "Bahşiş tutarı (₺). Hesaba eklenmez; nakitte para üstünden düşülür, kartta karttan çekilir.", Tip, true, [10, 20, 50, 100]));
        if (value is { } v && v >= 0) Tip = v;
    }

    [RelayCommand] private void ClearTip() => Tip = 0;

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
    private async Task PayAsync(PayOption option)
    {
        if (Check is null) return;
        var method = option.Method;
        var customer = Check.Delivery;
        var amount = Math.Round(Amount, 2);
        // Puanla ödemede tutar girilmediyse puanın yettiği kadarı ödenir
        if (method.Kind == PaymentKindDto.Loyalty && AmountInput.Length == 0 && customer is not null)
            amount = Math.Min(Remaining, Math.Floor(customer.LoyaltyPoints * 100) / 100);
        if (amount <= 0) { Shell.Toast("Ödenecek tutar yok.", isError: true); return; }
        if (amount > Remaining) { await Shell.ShowMessageAsync("Ödeme", $"Tutar kalan hesaptan ({Remaining:N2} ₺) fazla. Para üstü için \"Alınan\" tutarı girin."); return; }

        var tip = Tip;
        if (tip > 0 && method.Kind is PaymentKindDto.OnAccount or PaymentKindDto.Loyalty)
        {
            await Shell.ShowMessageAsync("Bahşiş", "Bahşiş veresiye veya puanla alınmaz. Bahşişi nakit/kart ödemesine ekleyin ya da kaldırın.");
            return;
        }
        decimal? received = method.Kind == PaymentKindDto.Cash ? Received : null;
        if (received is { } r && r < amount + tip)
        {
            await Shell.ShowMessageAsync("Ödeme", tip > 0 ? $"Alınan tutar, ödenecek tutar + bahşişten ({amount + tip:N2} ₺) az." : "Alınan tutar, ödenecek tutardan az.");
            return;
        }
        if (method.Kind == PaymentKindDto.OnAccount &&
            !await Shell.ConfirmAsync("Veresiye", $"{amount:N2} ₺ {customer?.Name} hesabına borç yazılsın mı?")) return;

        CheckDto? check = null;
        async Task Send(string? pin) => check = await Api.PostAsync<CheckDto>($"/api/checks/{checkId}/payments",
            new PaymentRequest(method.Id, amount, received, _allocations, tip > 0 ? tip : null, pin));
        // Veresiye yetkisi yoksa yetkili kişinin PIN'i istenir
        var ok = method.Kind == PaymentKindDto.OnAccount ? await Shell.RunWithApprovalAsync(Send) : await Shell.RunAsync(() => Send(null));
        if (!ok || check is null) return;

        var change = received is { } rr ? rr - amount - tip : 0;
        ResetInput();
        Check = check;
        Shell.CustomerDisplay.PaymentMade(check, change);

        if (change > 0) await Shell.ShowMessageAsync("PARA ÜSTÜ", $"{change:N2} ₺");
        if (check.Status == CheckStatusDto.Paid)
        {
            var earned = check.Delivery is { CustomerId: not null } d && customer is not null && d.LoyaltyPoints > customer.LoyaltyPoints
                ? $" {d.Name} {d.LoyaltyPoints - customer.LoyaltyPoints:N2} puan kazandı." : "";
            Shell.Toast("Hesap kapandı. Afiyet olsun!" + earned, seconds: earned.Length > 0 ? 6 : 4);
            await Shell.NavigateAsync(new FloorViewModel(Shell));
        }
        else
        {
            Shell.Toast($"{amount:N2} ₺ {method.Name} alındı. Kalan: {check.Remaining:N2} ₺");
        }
    }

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

/// <summary>Ödeme düğmesi: Detail örn. "120 puan", "kalan limit 500 ₺".</summary>
public sealed record PayOption(AdminPaymentMethod Method, string Name, string? Detail);
