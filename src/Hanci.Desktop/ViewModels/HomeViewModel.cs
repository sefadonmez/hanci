using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Ana menü kutucuğu. Wide: iki kat genişlikte.</summary>
public sealed record HomeTile(string Icon, string Title, string Subtitle, string Color, Func<Task> Open, bool Wide = false);

/// <summary>
/// Ana menü (metro kutucukları): kasa, rapor veya yönetim yetkisi olan personel girişte burayı görür.
/// Sadece sipariş alan garson doğrudan salon ekranına gider.
/// </summary>
public sealed partial class HomeViewModel : PageViewModel
{
    public HomeViewModel(ShellViewModel shell) : base(shell)
    {
        var s = shell.Session;
        var tiles = new List<HomeTile>
        {
            new("🍽", "Masalar", "Salon planı ve siparişler", "#0F766E", () => Shell.NavigateAsync(new FloorViewModel(Shell)), Wide: true),
            new("🛵", "Paket Servis", "Telefonla gelen sipariş", "#C2410C", () => OrderStarter.StartAsync(Shell, OrderTypeDto.Delivery)),
            new("🛍", "Gel-Al", "Gelip alacak müşteri", "#D97706", () => OrderStarter.StartAsync(Shell, OrderTypeDto.TakeAway)),
            new("📅", "Rezervasyon", "Masa ayırma defteri", "#0891B2", () => Shell.NavigateAsync(new ReservationsViewModel(Shell))),
            new("☎", "Aramalar", "Gelen aramalar, geri dönüş", "#7C2D12", () => Shell.NavigateAsync(new CallsViewModel(Shell))),
            new("🍳", "Mutfak Ekranı", "Bekleyen siparişler, hazır", "#B45309", () => Shell.NavigateAsync(new KitchenViewModel(Shell))),
        };
        if (s.Can(Permissions.TakePayment))
            tiles.Add(new("💰", "Kasa", "Kasa aç/kapat, giriş-çıkış, gün sonu", "#15803D", () => Shell.NavigateAsync(new CashViewModel(Shell)), Wide: true));
        if (s.Can(Permissions.ViewReports))
            tiles.Add(new("📊", "Raporlar", "Gün, tarih aralığı, işlem kaydı", "#7C3AED", () => Shell.NavigateAsync(new ReportsViewModel(Shell))));
        if (s.Can(Permissions.ManageStock))
            tiles.Add(new("📦", "Stok ve Maliyet", "Stok, reçete, sayım, kâr", "#4D7C0F", () => Shell.NavigateAsync(new StockViewModel(Shell))));
        if (s.Can(Permissions.ManageMenu))
            tiles.Add(new("📋", "Menü ve Ürünler", "Kategori, ürün, fiyat, seçenek", "#2563EB", () => Admin(AdminViewModel.TabProducts)));
        if (s.Can(Permissions.ManageSettings))
            tiles.Add(new("🗺", "Salon ve Masalar", "Salon ekle, masa ekle/sil", "#0E7490", () => Admin(AdminViewModel.TabAreas)));
        if (s.Can(Permissions.ManageUsers))
            tiles.Add(new("👥", "Personel", "Personel, PIN, yetkiler", "#BE185D", () => Admin(AdminViewModel.TabUsers)));
        if (s.Can(Permissions.ManageSettings))
        {
            tiles.Add(new("🖨", "Yazıcı ve Cihazlar", "Mutfak/bar yazıcısı, cihazlar", "#475569", () => Admin(AdminViewModel.TabDevices)));
            tiles.Add(new("📇", "Müşteriler", "Paket servis müşteri kartları", "#9333EA", () => Admin(AdminViewModel.TabCustomers)));
            tiles.Add(new("💳", "Ödeme ve Fiyat", "Ödeme tipleri, fiyat listeleri", "#4D7C0F", () => Admin(AdminViewModel.TabPayments)));
            tiles.Add(new("⚙", "Ayarlar ve Yedek", "Restoran bilgisi, fiş, yedekleme", "#334155", () => Admin(AdminViewModel.TabSettings)));
            tiles.Add(new("🔄", "Güncelleme", $"Sürüm {Services.ClientUpdater.CurrentVersion}", "#0369A1", () => Shell.NavigateAsync(new UpdateViewModel(Shell))));
        }
        tiles.Add(new("🚪", "Çıkış", "Oturumu kapat", "#B91C1C", () => Shell.LogoutAsync()));
        Tiles = tiles;
    }

    public List<HomeTile> Tiles { get; }
    public string Greeting => $"Hoş geldiniz, {Session.User?.FullName}";
    public string Today => DateTime.Now.ToString("d MMMM yyyy, dddd", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));

    [ObservableProperty] public partial int OccupiedTables { get; set; }
    [ObservableProperty] public partial int TotalTables { get; set; }
    [ObservableProperty] public partial int OpenDeliveries { get; set; }
    [ObservableProperty] public partial int OpenTakeAways { get; set; }
    [ObservableProperty] public partial decimal OpenTotal { get; set; }
    /// <summary>Yeni sürüm hazırsa ana menüde gösterilen uyarı (sadece ayar yetkisi olana).</summary>
    [ObservableProperty] public partial string? UpdateBanner { get; set; }

    [RelayCommand] private Task OpenUpdateAsync() => Shell.NavigateAsync(new UpdateViewModel(Shell));

    /// <summary>Kritik seviyenin altına düşen stok kalemi varsa uyarı (sadece stok yetkisi olana).</summary>
    [ObservableProperty] public partial string? StockBanner { get; set; }

    [RelayCommand] private Task OpenStockAsync() => Shell.NavigateAsync(new StockViewModel(Shell) { OnlyCritical = true });

    private async Task LoadStockBannerAsync()
    {
        if (!Session.Can(Permissions.ManageStock)) return;
        try
        {
            var n = await Api.GetAsync<int>("/api/stock/critical-count");
            StockBanner = n > 0 ? $"{n} stok kalemi kritik seviyede  ·  sipariş vermek için dokunun" : null;
        }
        catch (Services.ApiException) { }
    }

    private void OnStockChanged() => ShellViewModel.OnUi(() => _ = LoadStockBannerAsync());

    /// <summary>Onay bekleyen yeni cihaz varsa uyarı (sadece ayar yetkisi olana).</summary>
    [ObservableProperty] public partial string? DeviceBanner { get; set; }

    [RelayCommand] private Task OpenDevicesAsync() => Admin(AdminViewModel.TabDevices);

    private async Task LoadDeviceBannerAsync()
    {
        if (!Session.Can(Permissions.ManageSettings)) return;
        try
        {
            var n = await Api.GetAsync<int>("/api/terminals/pending-count");
            DeviceBanner = n > 0 ? $"{n} yeni cihaz onay bekliyor  ·  tanıyorsanız onaylamak, tanımıyorsanız silmek için dokunun" : null;
        }
        catch (Services.ApiException) { }
    }

    private Task Admin(int tab) => Shell.NavigateAsync(new AdminViewModel(Shell, tab));

    [RelayCommand] private Task OpenAsync(HomeTile tile) => tile.Open();

    public override async Task OnShownAsync()
    {
        Session.Hub.TablesChanged += OnTablesChanged;
        Session.Hub.StockChanged += OnStockChanged;
        await LoadStatsAsync();
        await LoadStockBannerAsync();
        await LoadDeviceBannerAsync();
        if (Session.Can(Permissions.ManageSettings))
        {
            try
            {
                var u = await Api.GetAsync<UpdateStatusDto>("/api/admin/update");
                UpdateBanner = u.Available is { } a && u.Phase == UpdatePhaseDto.Ready
                    ? $"Yeni sürüm hazır: Hancı {a.Version}{(u.ScheduledForDayEnd ? "  ·  gün sonunda kurulacak" : "  ·  kurmak için dokunun")}"
                    : u is { LastResult: { } r, LastResultOk: false, LastResultAt: { } at } && DateTimeOffset.Now - at < TimeSpan.FromDays(3)
                        ? $"Son güncelleme başarısız: {r}" : null;
            }
            catch (Services.ApiException) { /* güncelleme bilgisi alınamadı: ana menü yine açılsın */ }
        }
    }

    public override void OnHidden()
    {
        Session.Hub.TablesChanged -= OnTablesChanged;
        Session.Hub.StockChanged -= OnStockChanged;
    }

    private void OnTablesChanged() =>
        ShellViewModel.OnUi(async () => { try { await LoadStatsAsync(); } catch (Services.ApiException) { } });

    private async Task LoadStatsAsync()
    {
        var areas = await Api.GetAsync<List<AreaDto>>("/api/floor");
        var orders = await Api.GetAsync<List<CheckDto>>("/api/checks/open-orders");
        var tables = areas.SelectMany(a => a.Tables).ToList();
        TotalTables = tables.Count;
        OccupiedTables = tables.Count(t => t.State != TableStateDto.Free);
        OpenDeliveries = orders.Count(o => o.OrderType == OrderTypeDto.Delivery);
        OpenTakeAways = orders.Count(o => o.OrderType == OrderTypeDto.TakeAway);
        OpenTotal = tables.Sum(t => t.OpenTotal ?? 0) + orders.Sum(o => o.Total);
    }
}
