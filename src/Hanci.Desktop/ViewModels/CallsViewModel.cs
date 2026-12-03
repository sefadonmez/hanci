using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Gelen aramalar (Caller ID): son aramalar, siparişe dönmeyenler, elle arama girişi.</summary>
public sealed partial class CallsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public ObservableCollection<CallLogDto> Calls { get; } = [];
    [ObservableProperty] public partial bool OnlyMissed { get; set; } = true;

    partial void OnOnlyMissedChanged(bool value) => _ = Shell.RunAsync(LoadAsync);

    public override async Task OnShownAsync()
    {
        Session.Hub.IncomingCall += OnIncoming;
        Session.Hub.TablesChanged += OnTables;
        await LoadAsync();
    }

    public override void OnHidden()
    {
        Session.Hub.IncomingCall -= OnIncoming;
        Session.Hub.TablesChanged -= OnTables;
    }

    private void OnIncoming(IncomingCallDto _) => Reload();
    private void OnTables() => Reload();
    private void Reload() => ShellViewModel.OnUi(async () => { try { await LoadAsync(); } catch (Services.ApiException) { } });

    private async Task LoadAsync()
    {
        var list = await Api.GetAsync<List<CallLogDto>>($"/api/calls?missed={(OnlyMissed ? "true" : "false")}");
        Calls.Clear();
        foreach (var c in list) Calls.Add(c);
    }

    /// <summary>Santral bağlı değilse veya denemek için: numarayı yaz, tüm ekranlara arama bildirimi gitsin.</summary>
    [RelayCommand]
    private async Task ManualCallAsync()
    {
        var phone = await Shell.ShowAsync<string>(new TextDialogViewModel("Elle Arama", "Arayan numara (0532 123 45 67)"));
        if (phone is null) return;
        await Shell.RunAsync(async () =>
        {
            var call = await Api.PostAsync<IncomingCallDto>("/api/calls", new IncomingCallRequest(phone, null, "Elle"));
            // Bildirim bu ekrana da gelir; gelmezse (bağlantı yoksa) pencere burada açılsın
            if (!Session.Hub.IsConnected) Shell.ShowIncomingCall(call);
            await LoadAsync();
        });
    }

    [RelayCommand]
    private async Task OpenAsync(CallLogDto call)
    {
        if (call.CheckId is { } id) { await Shell.NavigateAsync(new OrderViewModel(Shell, id)); return; }
        // Geri dönüş: numara dolu paket siparişi açılır (kayıtlı müşteriyse adresi telefondan bulunur), arama siparişe bağlanır
        await OrderStarter.StartAsync(Shell, OrderTypeDto.Delivery,
            new DeliveryDto(null, null, call.Phone, null, null, null, null, null, null, null, 0),
            check => Api.PostAsync($"/api/calls/{call.Id}/link", new LinkCallRequest(check.Id)));
    }

    [RelayCommand]
    private Task HandledAsync(CallLogDto call) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/calls/{call.Id}/handled");
        await LoadAsync();
    });

    [RelayCommand] private Task BackAsync() => Shell.GoHomeAsync();
}

/// <summary>
/// Telefon çalınca açılan pencere: arayan müşteri, adresi, puanı, borcu ve son siparişleri.
/// "Paket sipariş" müşteri bilgisi dolu olarak siparişi açar; "Aynısını tekrarla" önceki siparişin ürünlerini ekler.
/// </summary>
public sealed partial class IncomingCallDialogViewModel : DialogViewModel
{
    private readonly ShellViewModel _shell;

    public IncomingCallDialogViewModel(ShellViewModel shell, IncomingCallDto call)
    {
        _shell = shell;
        Call = call;
        Title = "☎  Gelen Arama";
    }

    public IncomingCallDto Call { get; }
    public string Caller => Call.Customer?.Name ?? (Call.Phone is null ? "Gizli numara" : "Yeni müşteri");
    public string? Address => Call.Customer is { Address: { } a } c ? a + (c.Directions is { } d ? $"  ({d})" : "") : null;
    public string Info => string.Join("  ·  ", new[]
    {
        Call.Customer is { OrderCount: > 0 } c ? $"{c.OrderCount} sipariş" : null,
        Call.Customer?.LastOrderAt is { } l ? $"son: {l.ToLocalTime():dd.MM.yyyy}" : null,
        Call.LoyaltyPoints > 0 ? $"⭐ {Call.LoyaltyPoints:N2} puan" : null,
        Call.AccountBalance > 0 ? $"borç {Call.AccountBalance:N2} ₺" : null,
        Call.Line is { } line ? $"hat {line}" : null,
        Call.Customer?.Note,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public bool HasPhone => Call.Phone is not null;
    public List<RecentOrderRow> Orders => Call.RecentOrders.Select(o => new RecentOrderRow(o)).ToList();

    private DeliveryDto Prefill() => Call.Customer is { } c
        ? new DeliveryDto(c.Id, c.Name, c.Phone, c.Address, c.Directions, null, null, null, null, null, c.OrderCount)
        : new DeliveryDto(null, null, Call.Phone, null, null, null, null, null, null, null, 0);

    private Task LinkAsync(CheckDto check) => _shell.Session.Api.PostAsync($"/api/calls/{Call.CallId}/link", new LinkCallRequest(check.Id));

    [RelayCommand]
    private async Task NewOrderAsync(OrderTypeDto type)
    {
        Close(null);
        await OrderStarter.StartAsync(_shell, type, Prefill(), LinkAsync);
    }

    [RelayCommand]
    private async Task RepeatAsync(RecentOrderRow order)
    {
        Close(null);
        var type = order.Order.OrderType == OrderTypeDto.TakeAway ? OrderTypeDto.TakeAway : OrderTypeDto.Delivery;
        await OrderStarter.StartAsync(_shell, type, Prefill(), async check =>
        {
            await _shell.Session.Api.PostAsync($"/api/checks/{check.Id}/repeat", new RepeatOrderRequest(order.Order.CheckId));
            await LinkAsync(check);
        });
    }

    /// <summary>Sipariş için aranmadı (tedarikçi, yanlış numara): listeden düşer.</summary>
    [RelayCommand]
    private async Task NotOrderAsync()
    {
        Close(null);
        await _shell.RunAsync(() => _shell.Session.Api.PostAsync($"/api/calls/{Call.CallId}/handled"));
    }
}

public sealed class RecentOrderRow(RecentOrderDto order)
{
    public RecentOrderDto Order { get; } = order;
    public string Header => $"{Order.At.ToLocalTime():dd.MM.yyyy HH:mm}  ·  #{Order.CheckNo}  ·  {Order.Total:N2} ₺";
    public string Lines => string.Join(", ", Order.Lines);
}
