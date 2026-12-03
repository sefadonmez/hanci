using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>
/// Mutfak ekranı (KDS): yazıcıya giden fişler ekranda kart olarak görünür. Aşçı "Hazır"a dokununca kart kalkar,
/// garsona "siparişi hazır" bildirimi gider. Yanlışlıkla kaldırılan kart "Hazır olanlar"dan geri alınır.
/// </summary>
public sealed partial class KitchenViewModel : PageViewModel
{
    /// <summary>Seçili hazırlama yerleri program açık kaldıkça hatırlanır (mutfak / bar ayrı ekran olabilir).</summary>
    private static HashSet<Guid>? _rememberedStations;

    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly HashSet<Guid> _seen = [];
    private bool _reloadQueued;
    private bool _firstLoad = true;

    public KitchenViewModel(ShellViewModel shell) : base(shell)
    {
        _ticker.Tick += (_, _) => { foreach (var t in Tickets) t.Refresh(); };
    }

    public ObservableCollection<StationToggle> Stations { get; } = [];
    public ObservableCollection<KitchenCard> Tickets { get; } = [];

    [ObservableProperty] public partial bool ShowReady { get; set; }
    [ObservableProperty] public partial bool SoundOn { get; set; } = true;
    [ObservableProperty] public partial int WaitingCount { get; set; }
    public bool IsKitchenTerminal => Session.Config.TerminalType == TerminalTypeDto.KitchenDisplay;

    partial void OnShowReadyChanged(bool value) => _ = Shell.RunAsync(LoadAsync);

    public override async Task OnShownAsync()
    {
        Session.Hub.KitchenChanged += OnKitchenChanged;
        _ticker.Start();
        var stations = await Api.GetAsync<List<KitchenStationDto>>("/api/kitchen/stations");
        Stations.Clear();
        foreach (var s in stations)
            Stations.Add(new StationToggle(s.Id, s.Name) { IsSelected = _rememberedStations?.Contains(s.Id) ?? true });
        await LoadAsync();
    }

    public override void OnHidden()
    {
        Session.Hub.KitchenChanged -= OnKitchenChanged;
        _ticker.Stop();
    }

    private void OnKitchenChanged()
    {
        if (_reloadQueued) return;
        _reloadQueued = true;
        ShellViewModel.OnUi(async () =>
        {
            await Task.Delay(300);
            _reloadQueued = false;
            try { await LoadAsync(); } catch (Services.ApiException) { /* bir sonraki bildirimde */ }
        });
    }

    private async Task LoadAsync()
    {
        var selected = Stations.Where(s => s.IsSelected).Select(s => s.Id).ToList();
        _rememberedStations = [.. selected];
        if (selected.Count == 0) { Tickets.Clear(); WaitingCount = 0; return; }
        var list = await Api.GetAsync<List<KitchenTicketDto>>(
            $"/api/kitchen/tickets?stations={string.Join(',', selected)}&ready={(ShowReady ? "true" : "false")}");
        Tickets.Clear();
        foreach (var t in list) Tickets.Add(new KitchenCard(t));
        if (!ShowReady)
        {
            WaitingCount = list.Count;
            var fresh = list.Where(t => _seen.Add(t.Id)).ToList();
            if (fresh.Count > 0 && !_firstLoad && SoundOn) System.Media.SystemSounds.Exclamation.Play();
            _firstLoad = false;
        }
    }

    [RelayCommand]
    private Task ToggleStationAsync(StationToggle s)
    {
        s.IsSelected = !s.IsSelected;
        return Shell.RunAsync(LoadAsync);
    }

    [RelayCommand]
    private Task ReadyAsync(KitchenCard card) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/kitchen/tickets/{card.Ticket.Id}/ready");
        Tickets.Remove(card);
        WaitingCount = Math.Max(0, WaitingCount - 1);
    });

    [RelayCommand]
    private Task RecallAsync(KitchenCard card) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/kitchen/tickets/{card.Ticket.Id}/recall");
        Tickets.Remove(card);
        Shell.Toast($"#{card.Ticket.CheckNo} tekrar bekleyenlerde.");
    });

    [RelayCommand] private Task RefreshAsync() => Shell.RunAsync(LoadAsync);
    [RelayCommand] private Task BackAsync() => IsKitchenTerminal ? Shell.LogoutAsync() : Shell.GoHomeAsync();
}

public sealed partial class StationToggle(Guid id, string name) : ObservableObject
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>Ekrandaki fiş kartı: bekleme süresine göre renk alır (8 dk sarı, 15 dk kırmızı).</summary>
public sealed partial class KitchenCard(KitchenTicketDto ticket) : ObservableObject
{
    public KitchenTicketDto Ticket { get; } = ticket;
    public string Header => $"{Ticket.Place}  ·  #{Ticket.CheckNo}";
    public string SubHeader => string.Join("  ·  ", new[] { Ticket.StationName, Ticket.WaiterName, Ticket.CustomerName }.Where(s => !string.IsNullOrEmpty(s)));
    public string Time => Ticket.CreatedAt.ToLocalTime().ToString("HH:mm");
    public string Elapsed => Ticket.ReadyAt is { } r
        ? $"hazır {r.ToLocalTime():HH:mm}"
        : (DateTimeOffset.UtcNow - Ticket.CreatedAt) is var span && span.TotalMinutes < 1 ? "yeni" : $"{(int)span.TotalMinutes} dk";
    public int Level => Ticket.ReadyAt is not null ? 0
        : (DateTimeOffset.UtcNow - Ticket.CreatedAt).TotalMinutes switch { >= 15 => 3, >= 8 => 2, _ => 1 };
    public bool IsReady => Ticket.ReadyAt is not null;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Elapsed));
        OnPropertyChanged(nameof(Level));
    }
}
