using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

public sealed record DayListItem(Guid Id, DateOnly Date, DateTimeOffset? ClosedAt)
{
    public string Text => $"{Date:dd.MM.yyyy}  {(ClosedAt is null ? "(açık)" : "")}";
}

public sealed record AuditRow(string At, string User, string Action, string Details);

/// <summary>Gün raporları, tarih aralığı raporu, işlem kaydı (kim neyi iptal etti).</summary>
public sealed partial class ReportsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    public ObservableCollection<DayListItem> Days { get; } = [];
    public ObservableCollection<AuditRow> Audit { get; } = [];

    [ObservableProperty] public partial DayListItem? SelectedDay { get; set; }
    [ObservableProperty] public partial DayReportDto? DayReport { get; set; }
    [ObservableProperty] public partial DateRangeReportDto? RangeReport { get; set; }
    [ObservableProperty] public partial DateTime RangeFrom { get; set; } = DateTime.Today.AddDays(-6);
    [ObservableProperty] public partial DateTime RangeTo { get; set; } = DateTime.Today;
    [ObservableProperty] public partial string AuditFilter { get; set; } = "";

    public List<Choice> AuditFilters { get; } =
    [
        new("Tümü", ""), new("İptaller", "Check.ItemCancelled"), new("İkramlar", "Check.ItemComplimentary"),
        new("İndirimler", "Check.Discount"), new("Ödeme iptalleri", "Check.PaymentVoided"), new("Masa taşıma / birleştirme / aktarma", "Check.TableMoved|Check.Merged|Check.ItemsTransferred"),
        new("Kasa ve gün sonu", "Cash.|Day."), new("Girişler", "User.Login"),
        new("Yönetim (menü, masa, personel, ayar)", "Product.|Category.|ModifierGroup.|PriceList.|Area.|Table.|DiningTable.|User.Saved|User.Deleted|Role.|Printer.|Station.|PreparationStation.|Terminal.|PaymentMethod.|Customer.|Settings.|Ticket."),
    ];

    private static readonly Dictionary<string, string> ActionNames = new()
    {
        ["Check.Opened"] = "Masa açıldı", ["Check.ItemCancelled"] = "İPTAL", ["Check.ItemComplimentary"] = "İKRAM",
        ["Check.DiscountAdded"] = "İndirim", ["Check.DiscountRemoved"] = "İndirim kaldırıldı", ["Check.TableMoved"] = "Masa taşındı",
        ["Check.Merged"] = "Masa birleştirildi", ["Check.ItemsTransferred"] = "Ürün aktarıldı", ["Check.Payment"] = "Ödeme",
        ["Check.PaymentVoided"] = "ÖDEME İPTALİ", ["Check.Closed"] = "Hesap kapandı", ["Check.Voided"] = "Boş adisyon kapatıldı",
        ["Check.BillPrinted"] = "Hesap fişi", ["Check.Dispatched"] = "Paket yola çıktı", ["Check.DispatchUndone"] = "Paket yolda geri alındı", ["Check.DeliveryUpdated"] = "Müşteri bilgisi değişti", ["Cash.SessionOpened"] = "Kasa açıldı", ["Cash.SessionClosed"] = "Kasa kapandı",
        ["Cash.In"] = "Kasaya giriş", ["Cash.Out"] = "Kasadan çıkış", ["Day.Opened"] = "Gün açıldı", ["Day.Closed"] = "Gün sonu",
        ["User.Login"] = "Giriş", ["User.LoginFailed"] = "Hatalı PIN", ["Product.SoldOut"] = "Tükendi", ["Product.Available"] = "Satışa açıldı",
        ["Product.Saved"] = "Ürün kaydedildi", ["Product.Deleted"] = "ÜRÜN SİLİNDİ",
        ["Category.Saved"] = "Kategori kaydedildi", ["Category.Deleted"] = "Kategori silindi",
        ["ModifierGroup.Saved"] = "Seçenek grubu kaydedildi", ["ModifierGroup.Deleted"] = "Seçenek grubu silindi",
        ["PriceList.Saved"] = "Fiyat listesi kaydedildi", ["PriceList.Deleted"] = "Fiyat listesi silindi",
        ["Area.Saved"] = "Salon kaydedildi", ["Area.Deleted"] = "SALON SİLİNDİ",
        ["Table.Saved"] = "Masa kaydedildi", ["Table.BulkAdded"] = "Toplu masa eklendi", ["DiningTable.Deleted"] = "MASA SİLİNDİ",
        ["User.Saved"] = "Personel kaydedildi", ["User.Deleted"] = "PERSONEL SİLİNDİ",
        ["Role.Saved"] = "Rol kaydedildi", ["Role.Deleted"] = "Rol silindi",
        ["Printer.Saved"] = "Yazıcı kaydedildi", ["Printer.Deleted"] = "Yazıcı silindi",
        ["Station.Saved"] = "Hazırlama yeri kaydedildi", ["PreparationStation.Deleted"] = "Hazırlama yeri silindi",
        ["Terminal.Saved"] = "Cihaz kaydedildi", ["Terminal.Deleted"] = "Cihaz silindi",
        ["PaymentMethod.Saved"] = "Ödeme tipi kaydedildi", ["PaymentMethod.Deleted"] = "Ödeme tipi silindi",
        ["Customer.Saved"] = "Müşteri kaydedildi", ["Customer.Deleted"] = "Müşteri silindi", ["Settings.Saved"] = "Ayarlar değişti", ["Ticket.Reprint"] = "Fiş tekrar basıldı", ["Ticket.Dismissed"] = "Fiş elle kapatıldı",
    };

    public override async Task OnShownAsync()
    {
        Days.Clear();
        foreach (var d in await Api.GetAsync<List<DayListItem>>("/api/reports/days")) Days.Add(d);
        SelectedDay = Days.FirstOrDefault();
    }

    partial void OnSelectedDayChanged(DayListItem? value)
    {
        if (value is null) return;
        _ = Shell.RunAsync(async () => DayReport = await Api.GetAsync<DayReportDto>($"/api/reports/days/{value.Id}"));
    }

    [RelayCommand]
    private Task PrintDayAsync() => Shell.RunAsync(async () =>
    {
        if (SelectedDay is null) return;
        await Api.PostAsync($"/api/reports/days/{SelectedDay.Id}/print");
        Shell.Toast("Rapor yazdırıldı.");
    });

    [RelayCommand]
    private Task LoadRangeAsync() => Shell.RunAsync(async () =>
        RangeReport = await Api.GetAsync<DateRangeReportDto>($"/api/reports/range?from={RangeFrom:yyyy-MM-dd}&to={RangeTo:yyyy-MM-dd}"));

    [RelayCommand]
    private Task LoadAuditAsync() => Shell.RunAsync(async () =>
    {
        var entries = await Api.GetAsync<List<AuditEntryDto>>(
            $"/api/reports/audit?from={RangeFrom:yyyy-MM-dd}&to={RangeTo:yyyy-MM-dd}&action={Uri.EscapeDataString(AuditFilter)}");
        Audit.Clear();
        foreach (var e in entries)
            Audit.Add(new AuditRow(e.At.ToLocalTime().ToString("dd.MM HH:mm"), e.UserName ?? "-",
                ActionNames.GetValueOrDefault(e.Action, e.Action), FormatDetails(e.Details)));
    });

    /// <summary>JSON ayrıntıyı okunur kısa metne çevirir: "ProductName: Rakı, Quantity: 1, Reason: ..."</summary>
    private static string FormatDetails(string? json)
    {
        if (string.IsNullOrEmpty(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return json;
            return string.Join("  ·  ", doc.RootElement.EnumerateObject()
                .Where(p => p.Value.ValueKind is not JsonValueKind.Null && !p.Name.EndsWith("Id", StringComparison.Ordinal) && p.Name != "ApprovedBy")
                .Select(p => p.Value.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", p.Value.EnumerateArray().Select(v => v.ToString()))
                    : p.Value.ToString()));
        }
        catch (JsonException) { return json; }
    }

    [RelayCommand] private Task BackAsync() => Shell.GoHomeAsync();
}
