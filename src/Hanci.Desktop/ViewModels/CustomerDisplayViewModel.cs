using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Hanci.Contracts;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

public enum CustomerDisplayMode { Idle, Order, Thanks }

public sealed record CustomerLine(string Name, string? Detail, string Quantity, decimal Total, bool IsComplimentary);

/// <summary>
/// Müşteri ekranı (ikinci monitör): kasada açık adisyonu ve ödemeyi müşteriye gösterir.
/// Adisyon veya ödeme sayfası açıkken kalemler ve toplam; ödeme bitince para üstü ve teşekkür; aksi hâlde logo / kampanya yazısı.
/// </summary>
public sealed partial class CustomerDisplayViewModel : ObservableObject
{
    private const int MaxLines = 12;
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly Session _session;
    private readonly DispatcherTimer _thanksTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private PageViewModel? _page;

    public CustomerDisplayViewModel(Session session)
    {
        _session = session;
        _thanksTimer.Tick += (_, _) => { _thanksTimer.Stop(); if (Mode == CustomerDisplayMode.Thanks) Refresh(); };
        ApplyConfig();
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsOrder), nameof(IsThanks))]
    public partial CustomerDisplayMode Mode { get; set; }
    public bool IsIdle => Mode == CustomerDisplayMode.Idle;
    public bool IsOrder => Mode == CustomerDisplayMode.Order;
    public bool IsThanks => Mode == CustomerDisplayMode.Thanks;

    public string RestaurantName => _session.RestaurantName is { Length: > 0 } n ? n : "Hoş geldiniz";
    [ObservableProperty] public partial string? Message { get; set; }
    [ObservableProperty] public partial ImageSource? Image { get; set; }

    public ObservableCollection<CustomerLine> Lines { get; } = [];
    [ObservableProperty] public partial string? MoreLinesText { get; set; }
    [ObservableProperty] public partial decimal Total { get; set; }
    [ObservableProperty] public partial decimal? Discount { get; set; }
    [ObservableProperty] public partial decimal? Extras { get; set; }
    [ObservableProperty] public partial decimal? Paid { get; set; }
    [ObservableProperty] public partial decimal? Remaining { get; set; }
    [ObservableProperty] public partial decimal? Received { get; set; }
    [ObservableProperty] public partial decimal? Change { get; set; }

    /// <summary>Ayar değişince (veya açılışta): boştaki yazı ve resim.</summary>
    public void ApplyConfig()
    {
        var c = _session.Config;
        Message = string.IsNullOrWhiteSpace(c.CustomerDisplayMessage) ? null : c.CustomerDisplayMessage.Trim();
        Image = LoadImage(c.CustomerDisplayImage);
        OnPropertyChanged(nameof(RestaurantName));
    }

    private static ImageSource? LoadImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // dosya kilitli kalmasın
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>Kasada sayfa değişti: adisyon / ödeme sayfasını izle.</summary>
    public void Attach(PageViewModel? page)
    {
        if (_page is not null) _page.PropertyChanged -= OnPagePropertyChanged;
        _page = page is OrderViewModel or PaymentViewModel ? page : null;
        if (_page is not null)
        {
            _page.PropertyChanged += OnPagePropertyChanged;
            _thanksTimer.Stop();
        }
        OnPropertyChanged(nameof(RestaurantName));
        if (_page is not null || Mode != CustomerDisplayMode.Thanks) Refresh();
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OrderViewModel.Check) or nameof(PaymentViewModel.Received) or nameof(PaymentViewModel.Change)
            or nameof(PaymentViewModel.Amount) or nameof(PaymentViewModel.Tip))
            Refresh();
    }

    /// <summary>Ödeme alındı: hesap kapandıysa teşekkür ve para üstü bir süre ekranda kalır.</summary>
    public void PaymentMade(CheckDto check, decimal change)
    {
        if (check.Status != CheckStatusDto.Paid) { Refresh(); return; }
        Show(check);
        Received = null;
        Change = change > 0 ? change : null;
        Mode = CustomerDisplayMode.Thanks;
        _thanksTimer.Stop();
        _thanksTimer.Start();
    }

    private void Refresh()
    {
        switch (_page)
        {
            case OrderViewModel { Check: { } check } when check.Status == CheckStatusDto.Open:
                Show(check);
                Received = null;
                Change = null;
                Mode = CustomerDisplayMode.Order;
                break;
            case PaymentViewModel { Check: { } check } p when check.Status == CheckStatusDto.Open:
                Show(check);
                Received = p.Received;
                Change = p.Change;
                Mode = CustomerDisplayMode.Order;
                break;
            default:
                Mode = CustomerDisplayMode.Idle;
                break;
        }
    }

    private void Show(CheckDto check)
    {
        var items = check.Items.Where(i => i.Status != CheckItemStatusDto.Cancelled && i.Quantity > 0).ToList();
        Lines.Clear();
        // Uzun adisyonda son eklenenler görünsün
        foreach (var i in items.Skip(Math.Max(0, items.Count - MaxLines)))
        {
            var name = i.PortionName is { Length: > 0 } p && p != "Normal" ? $"{i.ProductName} ({p})" : i.ProductName;
            var detail = i.Modifiers.Count > 0 ? string.Join(", ", i.Modifiers) : null;
            Lines.Add(new CustomerLine(name, detail, i.Quantity.ToString("0.##", Tr), i.LineTotal, i.IsComplimentary));
        }
        MoreLinesText = items.Count > MaxLines ? $"… ve {items.Count - MaxLines} kalem daha" : null;
        Total = check.Total;
        Discount = check.DiscountTotal > 0 ? check.DiscountTotal : null;
        var extras = check.ServiceChargeTotal + check.CoverChargeTotal;
        Extras = extras > 0 ? extras : null;
        Paid = check.PaidTotal > 0 ? check.PaidTotal : null;
        Remaining = check.PaidTotal > 0 ? check.Remaining : null;
    }
}
