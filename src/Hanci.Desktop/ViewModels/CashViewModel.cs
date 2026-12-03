using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Kasa açma, kasaya giriş/çıkış, kasa sayımı ve gün sonu.</summary>
public sealed partial class CashViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSession), nameof(HasDay))] public partial DayStatusDto? Status { get; set; }
    [ObservableProperty] public partial SessionSummaryDto? Summary { get; set; }
    [ObservableProperty] public partial DayReportDto? DayReport { get; set; }
    /// <summary>Bugünkü kasa giriş / çıkışları (gider defteri).</summary>
    public System.Collections.ObjectModel.ObservableCollection<CashMovementDto> Movements { get; } = [];
    [ObservableProperty] public partial decimal MovementsOut { get; set; }
    [ObservableProperty] public partial decimal MovementsIn { get; set; }

    public bool HasSession => Status?.MySession is not null;
    public bool HasDay => Status?.BusinessDayId is not null;
    public bool CanCloseDay => Session.Can(Permissions.CloseBusinessDay);
    public bool CanMoveCash => Session.Can(Permissions.CashInOut);

    public override async Task OnShownAsync()
    {
        Session.Hub.DayChanged += OnDayChanged;
        await LoadAsync();
    }

    public override void OnHidden() => Session.Hub.DayChanged -= OnDayChanged;
    private void OnDayChanged() => ShellViewModel.OnUi(async () => { try { await LoadAsync(); } catch (Services.ApiException) { } });

    private async Task LoadAsync()
    {
        Status = await Api.GetAsync<DayStatusDto>("/api/cash/status");
        Summary = HasSession ? await Api.GetAsync<SessionSummaryDto>("/api/cash/sessions/mine") : null;
        Movements.Clear();
        foreach (var m in await Api.GetAsync<List<CashMovementDto>>("/api/cash/movements")) Movements.Add(m);
        MovementsOut = Movements.Where(m => m.Type == CashMovementTypeDto.Out).Sum(m => m.Amount);
        MovementsIn = Movements.Where(m => m.Type == CashMovementTypeDto.In).Sum(m => m.Amount);
    }

    /// <summary>Fiş yazıcısına bağlı para çekmecesini açar (bozuk para vb.). Kayıt altına alınır.</summary>
    [RelayCommand]
    private Task OpenDrawerAsync() => Shell.RunAsync(async () =>
    {
        await Api.PostAsync("/api/cash/drawer");
        Shell.Toast("Çekmece açıldı.");
    });

    /// <summary>Veresiye borçluları: tahsilat buradan alınır.</summary>
    [RelayCommand]
    private Task DebtorsAsync() => Shell.RunAsync(async () =>
    {
        var debtors = await Api.GetAsync<List<DebtorDto>>("/api/customers/debtors");
        if (debtors.Count == 0) { await Shell.ShowMessageAsync("Veresiye", "Borcu olan müşteri yok."); return; }
        var pick = await Shell.ShowAsync<Guid?>(new ChoiceDialogViewModel($"Veresiye Defteri · toplam {debtors.Sum(d => d.AccountBalance):N2} ₺",
            debtors.Select(d => new Choice($"{d.Name}  ·  {d.AccountBalance:N2} ₺", d.CustomerId,
                $"{(d.Phone.Length == 10 ? "0" + d.Phone : d.Phone)}{(d.LastSaleAt is { } at ? $" · son veresiye {at.ToLocalTime():dd.MM.yyyy}" : "")}"))));
        if (pick is not { } id) return;
        await CustomerAccountDialogViewModel.ShowAsync(Shell, id);
        await LoadAsync();
    });

    [RelayCommand]
    private Task OpenSessionAsync() => Shell.RunAsync(async () =>
    {
        var amount = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Kasa Aç", "Kasadaki açılış (bozuk para) tutarı", null, true, [0, 200, 500, 1000]));
        if (amount is not { } a) return;
        await Api.PostAsync<CashSessionDto>("/api/cash/sessions", new OpenSessionRequest(a));
        Shell.Toast("Kasa açıldı.");
        await LoadAsync();
    });

    [RelayCommand]
    private Task MovementAsync(CashMovementTypeDto type) => Shell.RunAsync(async () =>
    {
        var title = type == CashMovementTypeDto.In ? "Kasaya Para Girişi" : "Kasadan Para Çıkışı";
        var amount = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel(title, "Tutar (₺)", null, true));
        if (amount is not { } a || a <= 0) return;
        var reason = await Shell.ShowAsync<string>(new TextDialogViewModel(title, "Açıklama",
            type == CashMovementTypeDto.Out ? ["Ekmekçi", "Manav", "Tüp / gaz", "Personel avansı", "Temizlik"] : ["Bozuk para", "Patron"]));
        if (reason is null) return;
        await Api.PostAsync("/api/cash/movements", new CashMovementRequest(type, a, reason));
        Shell.Toast($"{title}: {a:N2} ₺");
        await LoadAsync();
    });

    [RelayCommand]
    private Task CloseSessionAsync() => Shell.RunAsync(async () =>
    {
        var counted = await Shell.ShowAsync<decimal?>(new NumberDialogViewModel("Kasa Sayımı", "Kasadaki nakdi sayıp toplamı girin (₺)", null, true));
        if (counted is not { } c) return;
        var summary = await Api.PostAsync<SessionSummaryDto>("/api/cash/sessions/mine/close", new CloseSessionRequest(c));
        var diff = summary.Difference ?? 0;
        await Shell.ShowMessageAsync("Kasa Kapandı",
            $"Olması gereken: {summary.ExpectedCash:N2} ₺\nSayılan: {c:N2} ₺\n\n" +
            (diff == 0 ? "Kasa tam, fark yok." : diff > 0 ? $"Kasa {diff:N2} ₺ FAZLA" : $"Kasa {-diff:N2} ₺ EKSİK"));
        await LoadAsync();
    });

    [RelayCommand]
    private Task CloseDayAsync() => Shell.RunAsync(async () =>
    {
        if (!await Shell.ConfirmAsync("Gün Sonu", "Gün sonu alınsın mı? Bu işlemden sonra bugünün kayıtları kapanır ve yeni gün başlar.")) return;
        DayReport = await Api.PostAsync<DayReportDto>("/api/cash/close-day");
        Shell.Toast("Gün sonu alındı.");
        await LoadAsync();
    });

    [RelayCommand]
    private Task PrintDayReportAsync() => Shell.RunAsync(async () =>
    {
        if (DayReport is null) return;
        await Api.PostAsync($"/api/reports/days/{DayReport.BusinessDayId}/print");
        Shell.Toast("Gün sonu raporu yazdırıldı.");
    });

    [RelayCommand] private Task BackAsync() => Shell.GoHomeAsync();
}
