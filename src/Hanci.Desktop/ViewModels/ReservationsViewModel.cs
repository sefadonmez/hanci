using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Rezervasyon defteri: güne göre liste, yeni / düzenle, geldi (masayı aç), iptal, gelmedi.</summary>
public sealed partial class ReservationsViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public ObservableCollection<ReservationRow> Items { get; } = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DateText))] public partial DateTime Date { get; set; } = DateTime.Today;
    [ObservableProperty] public partial bool ShowAll { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }
    public string DateText => Date.ToString("d MMMM yyyy, dddd", Tr) + (Date == DateTime.Today ? "  (bugün)" : Date == DateTime.Today.AddDays(1) ? "  (yarın)" : "");
    public bool CanManage => Session.Can(Permissions.ManageReservations);

    private List<ReservationDto> _all = [];

    partial void OnDateChanged(DateTime value) => _ = Shell.RunAsync(LoadAsync);
    partial void OnShowAllChanged(bool value) => Fill();

    public override async Task OnShownAsync()
    {
        Session.Hub.ReservationsChanged += OnChanged;
        await LoadAsync();
    }

    public override void OnHidden() => Session.Hub.ReservationsChanged -= OnChanged;
    private void OnChanged() => ShellViewModel.OnUi(async () => { try { await LoadAsync(); } catch (Services.ApiException) { } });

    private async Task LoadAsync()
    {
        var d = DateOnly.FromDateTime(Date);
        _all = await Api.GetAsync<List<ReservationDto>>($"/api/reservations?from={d:yyyy-MM-dd}&to={d:yyyy-MM-dd}");
        Fill();
    }

    private void Fill()
    {
        Items.Clear();
        foreach (var r in _all.Where(r => ShowAll || r.Status == ReservationStatusDto.Booked)) Items.Add(new ReservationRow(r));
        var booked = _all.Where(r => r.Status == ReservationStatusDto.Booked).ToList();
        Summary = booked.Count == 0 ? "Bu gün için bekleyen rezervasyon yok."
            : $"{booked.Count} rezervasyon · {booked.Sum(r => r.GuestCount)} kişi";
    }

    [RelayCommand] private void PrevDay() => Date = Date.AddDays(-1);
    [RelayCommand] private void NextDay() => Date = Date.AddDays(1);
    [RelayCommand] private void Today() => Date = DateTime.Today;

    [RelayCommand] private Task NewAsync() => EditAsync(null);

    [RelayCommand]
    private Task EditAsync(ReservationRow? row) => Shell.RunAsync(async () =>
    {
        var areas = await Api.GetAsync<List<AreaDto>>("/api/floor");
        var tables = areas.SelectMany(a => a.Tables.Select(t => new Option<Guid?>(t.Id, $"{a.Name} / {t.Name}{(t.Capacity > 0 ? $" ({t.Capacity} kişilik)" : "")}"))).ToList();
        var request = await Shell.ShowAsync<SaveReservationRequest>(new ReservationDialogViewModel(row?.Dto, Date, tables));
        if (request is null) return;
        await Api.PostAsync<Guid>("/api/reservations", request);
        Shell.Toast(row is null ? "Rezervasyon kaydedildi." : "Rezervasyon güncellendi.");
        if (DateOnly.FromDateTime(request.At.LocalDateTime) != DateOnly.FromDateTime(Date)) Date = request.At.LocalDateTime.Date;
        else await LoadAsync();
    });

    /// <summary>Müşteri geldi: masa boşsa açılır ve siparişe geçilir.</summary>
    [RelayCommand]
    private Task ArrivedAsync(ReservationRow row) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/reservations/{row.Dto.Id}/status", new ReservationStatusRequest(ReservationStatusDto.Arrived));
        if (row.Dto.TableId is { } tableId)
        {
            var table = (await Api.GetAsync<List<AreaDto>>("/api/floor")).SelectMany(a => a.Tables).FirstOrDefault(t => t.Id == tableId);
            if (table is { State: TableStateDto.Free } && await Shell.ConfirmAsync("Müşteri Geldi", $"Masa {table.Name} {row.Dto.GuestCount} kişi için açılsın mı?"))
            {
                var check = await Api.PostAsync<CheckDto>("/api/checks", new OpenCheckRequest(tableId, OrderTypeDto.DineIn, row.Dto.GuestCount));
                await Shell.NavigateAsync(new OrderViewModel(Shell, check.Id));
                return;
            }
        }
        Shell.Toast($"{row.Dto.CustomerName}: geldi olarak işaretlendi.");
        await LoadAsync();
    });

    [RelayCommand]
    private async Task CancelReservationAsync(ReservationRow row)
    {
        if (!await Shell.ConfirmAsync("Rezervasyon İptali", $"{row.Dto.CustomerName} ({row.TimeText}, {row.Dto.GuestCount} kişi) rezervasyonu iptal edilsin mi?")) return;
        await SetStatusAsync(row, ReservationStatusDto.Cancelled, "iptal edildi");
    }

    [RelayCommand] private Task NoShowAsync(ReservationRow row) => SetStatusAsync(row, ReservationStatusDto.NoShow, "gelmedi olarak işaretlendi");
    [RelayCommand] private Task RestoreAsync(ReservationRow row) => SetStatusAsync(row, ReservationStatusDto.Booked, "tekrar bekleniyor");

    private Task SetStatusAsync(ReservationRow row, ReservationStatusDto status, string text) => Shell.RunAsync(async () =>
    {
        await Api.PostAsync($"/api/reservations/{row.Dto.Id}/status", new ReservationStatusRequest(status));
        Shell.Toast($"{row.Dto.CustomerName}: {text}.");
        await LoadAsync();
    });

    [RelayCommand] private Task BackAsync() => Shell.GoHomeAsync();
}

public sealed class ReservationRow(ReservationDto dto)
{
    public ReservationDto Dto { get; } = dto;
    public string TimeText => Dto.At.ToLocalTime().ToString("HH:mm");
    public string EndText => Dto.At.AddMinutes(Dto.DurationMinutes).ToLocalTime().ToString("HH:mm");
    public string PhoneText => Dto.Phone is { Length: 10 } p ? "0" + p : Dto.Phone ?? "";
    public bool IsBooked => Dto.Status == ReservationStatusDto.Booked;
    public string StatusText => Dto.Status switch
    {
        ReservationStatusDto.Arrived => "Geldi",
        ReservationStatusDto.Cancelled => "İptal",
        ReservationStatusDto.NoShow => "Gelmedi",
        _ => DateTimeOffset.Now > Dto.At.AddMinutes(15) ? "Gecikti" : "Bekleniyor",
    };
    public bool IsLate => IsBooked && DateTimeOffset.Now > Dto.At.AddMinutes(15);
}

/// <summary>Rezervasyon formu.</summary>
public sealed partial class ReservationDialogViewModel : DialogViewModel, ISubmitTarget
{
    private readonly Guid _id;

    public ReservationDialogViewModel(ReservationDto? r, DateTime day, List<Option<Guid?>> tables)
    {
        _id = r?.Id ?? Guid.Empty;
        Title = r is null ? "Yeni Rezervasyon" : "Rezervasyonu Düzenle";
        Tables = [new(null, "(masa sonra seçilecek)"), .. tables];
        if (r is not null)
        {
            Name = r.CustomerName;
            Phone = r.Phone is { Length: 10 } p ? "0" + p : r.Phone ?? "";
            Guests = r.GuestCount.ToString();
            Day = r.At.LocalDateTime.Date;
            Time = r.At.ToLocalTime().ToString("HH:mm");
            Duration = r.DurationMinutes;
            TableId = r.TableId;
            Note = r.Note ?? "";
        }
        else
        {
            Day = day;
            // Bugün için: bir saat sonrası, yarım saate yuvarlanmış
            var next = DateTime.Now.AddHours(1);
            var rounded = new DateTime(next.Year, next.Month, next.Day, next.Hour, 0, 0).AddMinutes(next.Minute < 30 ? 30 : 60);
            Time = day == DateTime.Today && rounded.Date == day ? rounded.ToString("HH:mm") : "20:00";
        }
    }

    public List<Option<Guid?>> Tables { get; }
    public List<Option<int>> Durations { get; } = [new(60, "1 saat"), new(90, "1,5 saat"), new(120, "2 saat"), new(180, "3 saat"), new(240, "4 saat")];
    public List<string> QuickTimes { get; } = ["12:00", "13:00", "19:00", "19:30", "20:00", "20:30", "21:00"];

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Phone { get; set; } = "";
    [ObservableProperty] public partial string Guests { get; set; } = "2";
    [ObservableProperty] public partial DateTime Day { get; set; }
    [ObservableProperty] public partial string Time { get; set; } = "20:00";
    [ObservableProperty] public partial int Duration { get; set; } = 120;
    [ObservableProperty] public partial Guid? TableId { get; set; }
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    [RelayCommand] private void PickTime(string t) => Time = t;

    public void Submit() => Ok();

    [RelayCommand]
    private void Ok()
    {
        if (string.IsNullOrWhiteSpace(Name)) { Error = "Ad yazın."; return; }
        if (!int.TryParse(Guests, out var g) || g < 1) { Error = "Kişi sayısını yazın."; return; }
        if (!TimeOnly.TryParseExact(Time.Trim().Replace('.', ':'), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
        { Error = "Saati SS:dd olarak yazın (örn. 20:30)."; return; }
        var local = Day.Date + t.ToTimeSpan();
        var at = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        var digits = new string(Phone.Where(char.IsAsciiDigit).ToArray());
        Close(new SaveReservationRequest(_id, Name.Trim(), digits.Length == 0 ? null : digits, g, at, Duration, TableId,
            string.IsNullOrWhiteSpace(Note) ? null : Note.Trim()));
    }
}
