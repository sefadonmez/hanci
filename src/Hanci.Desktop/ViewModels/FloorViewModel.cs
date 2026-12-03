using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Salon planı: masalar renkleriyle (boş / dolu / hesap istendi), paket ve gel-al siparişleri.</summary>
public sealed partial class FloorViewModel : PageViewModel
{
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _reloadQueued;

    public FloorViewModel(ShellViewModel shell) : base(shell)
    {
        _ticker.Tick += (_, _) => OnPropertyChanged(nameof(Tables)); // geçen süreleri tazele
    }

    public ObservableCollection<AreaDto> Areas { get; } = [];
    public ObservableCollection<CheckDto> OpenOrders { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Tables))] public partial AreaDto? SelectedArea { get; set; }
    // Her okumada yeni liste: 30 sn'lik tazelemede "kaç dakikadır açık" yazıları yeniden hesaplansın.
    public IReadOnlyList<TableDto> Tables => SelectedArea?.Tables.ToList() ?? [];

    [ObservableProperty] public partial int OccupiedCount { get; set; }
    [ObservableProperty] public partial decimal OpenTotal { get; set; }

    public bool CanCash => Session.Can(Permissions.TakePayment);
    public bool CanReports => Session.Can(Permissions.ViewReports);
    public bool CanAdmin => Session.Can(Permissions.ManageMenu) || Session.Can(Permissions.ManageSettings) || Session.Can(Permissions.ManageUsers);

    public override async Task OnShownAsync()
    {
        Session.Hub.TablesChanged += OnTablesChanged;
        _ticker.Start();
        await LoadAsync();
    }

    public override void OnHidden()
    {
        Session.Hub.TablesChanged -= OnTablesChanged;
        _ticker.Stop();
    }

    private void OnTablesChanged()
    {
        // Art arda gelen bildirimleri tek yenilemeye indir
        if (_reloadQueued) return;
        _reloadQueued = true;
        ShellViewModel.OnUi(async () =>
        {
            await Task.Delay(300);
            _reloadQueued = false;
            try { await LoadAsync(); } catch (Services.ApiException) { /* bir sonraki bildirimde tekrar */ }
        });
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        var selectedId = SelectedArea?.Id;
        var areas = await Api.GetAsync<List<AreaDto>>("/api/floor");
        var orders = await Api.GetAsync<List<CheckDto>>("/api/checks/open-orders");

        Areas.Clear();
        foreach (var a in areas) Areas.Add(a);
        SelectedArea = Areas.FirstOrDefault(a => a.Id == selectedId) ?? Areas.FirstOrDefault();

        OpenOrders.Clear();
        foreach (var o in orders) OpenOrders.Add(o);

        var all = areas.SelectMany(a => a.Tables).Where(t => t.State != TableStateDto.Free).ToList();
        OccupiedCount = all.Count;
        OpenTotal = all.Sum(t => t.OpenTotal ?? 0) + orders.Sum(o => o.Total);
    }

    [RelayCommand] private void SelectArea(AreaDto area) => SelectedArea = area;

    [RelayCommand]
    private Task OpenTableAsync(TableDto table) => Shell.RunAsync(async () =>
    {
        if (table.OpenCheckId is { } id)
        {
            await Shell.NavigateAsync(new OrderViewModel(Shell, id));
            return;
        }
        var guests = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel($"Masa {table.Name}", "Kaç kişi?", null, false, [1, 2, 3, 4, 5, 6, 8, 10]));
        if (guests is not { } g || g < 1) return;
        var check = await Api.PostAsync<CheckDto>("/api/checks", new OpenCheckRequest(table.Id, OrderTypeDto.DineIn, (int)g));
        await Shell.NavigateAsync(new OrderViewModel(Shell, check.Id));
    });

    [RelayCommand] private Task NewOrderAsync(OrderTypeDto type) => OrderStarter.StartAsync(Shell, type);
    public bool HasHome => Shell.UserHasHome;
    [RelayCommand] private Task HomeAsync() => Shell.GoHomeAsync();

    [RelayCommand] private Task OpenOrderAsync(CheckDto check) => Shell.NavigateAsync(new OrderViewModel(Shell, check.Id));
    [RelayCommand] private Task CashAsync() => Shell.NavigateAsync(new CashViewModel(Shell));
    [RelayCommand] private Task ReportsAsync() => Shell.NavigateAsync(new ReportsViewModel(Shell));
    [RelayCommand] private Task AdminAsync() => Shell.NavigateAsync(new AdminViewModel(Shell));
    [RelayCommand] private Task ReservationsAsync() => Shell.NavigateAsync(new ReservationsViewModel(Shell));
    [RelayCommand] private Task CallsAsync() => Shell.NavigateAsync(new CallsViewModel(Shell));
    [RelayCommand] private Task KitchenAsync() => Shell.NavigateAsync(new KitchenViewModel(Shell));
    [RelayCommand] private Task LogoutAsync() => Shell.LogoutAsync();
}
