using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

/// <summary>
/// Paket servis / gel-al müşteri bilgisi. Telefon yazıldıkça kayıtlı müşteriler listelenir;
/// birine dokununca ad ve adres otomatik dolar. Paket serviste ad, telefon ve adres zorunlu.
/// </summary>
public sealed partial class DeliveryDialogViewModel : DialogViewModel, ISubmitTarget
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly ApiClient _api;
    private CancellationTokenSource? _searchCts;

    public DeliveryDialogViewModel(ApiClient api, OrderTypeDto type, IEnumerable<AdminPaymentMethod> methods, DeliveryDto? current = null)
    {
        _api = api;
        IsDelivery = type == OrderTypeDto.Delivery;
        IsDineIn = type == OrderTypeDto.DineIn;
        Title = IsDelivery ? "Paket Servis – Müşteri Bilgisi" : IsDineIn ? "Masaya Müşteri (puan / veresiye)" : "Gel-Al – Müşteri (isteğe bağlı)";
        // Puanla ödeme önceden planlanmaz (kasada müşterinin puanına bakılarak seçilir)
        PaymentOptions = methods.Where(m => m.Kind != PaymentKindDto.Loyalty).Select(m => new PaymentOption(m.Id, m.Name, m.Kind)).ToList();
        Consent = current?.HasConsent == true;

        if (current is not null)
        {
            Name = current.Name ?? "";
            Address = current.Address ?? "";
            Directions = current.Directions ?? "";
            ChangeFor = current.ChangeFor is { } c ? c.ToString("0.##", Tr) : "";
            SelectedPayment = PaymentOptions.FirstOrDefault(p => p.Id == current.PaymentMethodId);
            Phone = current.Phone is { Length: 10 } p ? "0" + p : current.Phone ?? ""; // telefon en son: aramayı tetikler
        }
        else if (IsDelivery)
        {
            SelectedPayment = PaymentOptions.FirstOrDefault(p => p.Kind == PaymentKindDto.Cash);
        }
    }

    public bool IsDelivery { get; }
    /// <summary>Masadaki hesaba müşteri bağlama: telefon zorunlu, adres / ödeme şekli sorulmaz.</summary>
    public bool IsDineIn { get; }
    public bool ShowSkip => !IsDelivery && !IsDineIn;
    /// <summary>KVKK: müşteri, bilgilerinin kaydedilmesine onay verdi.</summary>
    [ObservableProperty] public partial bool Consent { get; set; }
    public List<PaymentOption> PaymentOptions { get; }
    public ObservableCollection<CustomerDto> Matches { get; } = [];

    [ObservableProperty] public partial string Phone { get; set; } = "";
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Address { get; set; } = "";
    [ObservableProperty] public partial string Directions { get; set; } = "";
    [ObservableProperty] public partial string ChangeFor { get; set; } = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCash))] public partial PaymentOption? SelectedPayment { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial string? CustomerInfo { get; set; }

    public bool IsCash => SelectedPayment?.Kind == PaymentKindDto.Cash;

    partial void OnSelectedPaymentChanged(PaymentOption? value)
    {
        foreach (var p in PaymentOptions) p.IsSelected = p == value;
    }

    private bool _suppressSearch;
    partial void OnPhoneChanged(string value) { if (!_suppressSearch) _ = SearchAsync(value); }

    private async Task SearchAsync(string text)
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 3) { Matches.Clear(); CustomerInfo = null; return; }
        try
        {
            await Task.Delay(250, cts.Token); // yazarken her tuşta sorgu atma
            var found = await _api.GetAsync<List<CustomerDto>>($"/api/checks/customers?q={Uri.EscapeDataString(digits)}");
            if (cts.IsCancellationRequested) return;
            Matches.Clear();
            foreach (var c in found) Matches.Add(c);

            // Numara tam eşleşiyorsa ve alanlar boşsa doğrudan doldur
            var normalized = digits.Length == 11 && digits.StartsWith('0') ? digits[1..] : digits;
            if (found.FirstOrDefault(c => c.Phone == normalized) is { } exact)
            {
                if (Name.Length == 0 && Address.Length == 0) Fill(exact);
                CustomerInfo = Info(exact);
            }
            else CustomerInfo = digits.Length >= 10 ? "Yeni müşteri: bilgileri girin, kaydedilecek." : null;
        }
        catch (TaskCanceledException) { }
        catch (ApiException) { /* arama yapılamadı: elle girilir */ }
    }

    private static string Info(CustomerDto c) =>
        c.OrderCount > 0 ? $"Kayıtlı müşteri · {c.OrderCount}. sipariş" + (c.LastOrderAt is { } l ? $" · son: {l.ToLocalTime():dd.MM.yyyy}" : "") : "Kayıtlı müşteri";

    private void Fill(CustomerDto c)
    {
        Name = c.Name;
        Address = c.Address ?? "";
        Directions = c.Directions ?? "";
        CustomerInfo = Info(c);
    }

    [RelayCommand]
    private void PickCustomer(CustomerDto c)
    {
        _searchCts?.Cancel();
        Fill(c);
        _suppressSearch = true;
        Phone = "0" + c.Phone;
        _suppressSearch = false;
        Matches.Clear();
        Error = null;
    }

    [RelayCommand] private void SelectPayment(PaymentOption option) => SelectedPayment = option;
    [RelayCommand] private void QuickChange(string value) => ChangeFor = value;

    public void Submit() => Ok();

    [RelayCommand]
    private void Ok()
    {
        var digits = new string(Phone.Where(char.IsAsciiDigit).ToArray());
        if (IsDelivery || IsDineIn)
        {
            if (digits.Length < 10) { Error = "Telefon numarasını yazın (0532 123 45 67)."; return; }
            if (string.IsNullOrWhiteSpace(Name)) { Error = "Müşteri adını yazın."; return; }
            if (IsDelivery && string.IsNullOrWhiteSpace(Address)) { Error = "Adresi yazın."; return; }
        }
        else if (digits.Length is > 0 and < 7) { Error = "Telefon numarası eksik."; return; }

        decimal? changeFor = null;
        if (IsCash && ChangeFor.Trim().Length > 0)
        {
            if (!decimal.TryParse(ChangeFor, NumberStyles.Number, Tr, out var c) || c <= 0) { Error = "Para üstü tutarı geçersiz."; return; }
            changeFor = c;
        }

        Close(new DeliveryInfo(
            NullIfEmpty(Name), digits.Length == 0 ? null : digits, NullIfEmpty(Address), NullIfEmpty(Directions),
            IsDineIn ? null : SelectedPayment?.Id, changeFor, Consent ? true : null));
    }

    /// <summary>Gel-al'da bilgi girmeden devam.</summary>
    [RelayCommand]
    private void Skip()
    {
        if (IsDineIn) Cancel();
        else Close(new DeliveryInfo(null, null, null, null, null, null));
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed partial class PaymentOption(Guid id, string name, PaymentKindDto kind) : ObservableObject
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    public PaymentKindDto Kind { get; } = kind;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>Paket / gel-al siparişi başlatma (ana menü ve salon ekranından).</summary>
public static class OrderStarter
{
    /// <summary>
    /// Yeni paket / gel-al siparişi. prefill: gelen aramadaki müşteri (Caller ID).
    /// opened: sipariş açıldıktan sonra (örn. aramayı siparişe bağlamak, önceki siparişi tekrarlamak).
    /// </summary>
    public static Task StartAsync(ShellViewModel shell, OrderTypeDto type, DeliveryDto? prefill = null, Func<CheckDto, Task>? opened = null) => shell.RunAsync(async () =>
    {
        var api = shell.Session.Api;
        var methods = await api.GetAsync<List<AdminPaymentMethod>>("/api/payment-methods");
        if (prefill is { PaymentMethodId: null } && type == OrderTypeDto.Delivery)
            prefill = prefill with { PaymentMethodId = methods.FirstOrDefault(m => m.Kind == PaymentKindDto.Cash)?.Id };
        var info = await shell.ShowAsync<DeliveryInfo>(new DeliveryDialogViewModel(api, type, methods, prefill));
        if (info is null) return;
        var check = await api.PostAsync<CheckDto>("/api/checks", new OpenCheckRequest(null, type, 1, info));
        if (opened is not null) await opened(check);
        await shell.NavigateAsync(new OrderViewModel(shell, check.Id));
    });

    /// <summary>Açık siparişin müşteri bilgisini düzenler.</summary>
    public static async Task<CheckDto?> EditAsync(ShellViewModel shell, CheckDto check)
    {
        CheckDto? result = null;
        await shell.RunAsync(async () =>
        {
            var api = shell.Session.Api;
            var methods = await api.GetAsync<List<AdminPaymentMethod>>("/api/payment-methods");
            var info = await shell.ShowAsync<DeliveryInfo>(new DeliveryDialogViewModel(api, check.OrderType, methods, check.Delivery));
            if (info is null) return;
            result = await api.PutAsync<CheckDto>($"/api/checks/{check.Id}/delivery", info);
        });
        return result;
    }
}
