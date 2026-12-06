using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

/// <summary>Sayfa ömrü: sayfa açılınca/kapanınca abonelikleri yönetmek için.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(ShellViewModel shell) => Shell = shell;
    public ShellViewModel Shell { get; }
    protected Session Session => Shell.Session;
    protected ApiClient Api => Shell.Session.Api;
    public virtual string Title => "";
    public virtual Task OnShownAsync() => Task.CompletedTask;
    public virtual void OnHidden() { }
}

/// <summary>
/// Ana pencerenin durumu: hangi sayfa açık, üstteki pencereler (diyaloglar), bildirim şeridi, meşgul göstergesi.
/// Diyaloglar ayrı pencere değil, ekranın üstünde katman olarak açılır (dokunmatikte daha rahat).
/// </summary>
public sealed partial class ShellViewModel : ObservableObject
{
    public ShellViewModel(Session session)
    {
        Session = session;
        CustomerDisplay = new CustomerDisplayViewModel(session);
        session.Hub.PrintFailed += message => OnUi(() => Toast(message, isError: true, seconds: 10));
        session.Hub.IncomingCall += call => OnUi(() => ShowIncomingCall(call));
        session.Hub.OrderReady += ready => OnUi(() =>
        {
            // Siparişi alan garsona; paket / gel-al ise kasaya da
            var me = Session.User;
            if (me is null || CurrentPage is KitchenViewModel) return;
            if (ready.WaiterId != me.Id && !(Session.Can(Contracts.Permissions.TakePayment) && !ready.Place.StartsWith("Masa", StringComparison.Ordinal))) return;
            System.Media.SystemSounds.Asterisk.Play();
            Toast($"🔔 {ready.Place} (#{ready.CheckNo}) siparişi hazır · {ready.StationName}", seconds: 10, isWarning: true);
        });
        session.Hub.ConnectionChanged += online => OnUi(() =>
        {
            Session.IsOnline = online;
            if (online) _ = CheckServerVersionAsync();
        });
        // Ana PC güncelleniyor: açık pencereleri kapat, herkes bekleme ekranına geçsin
        session.Hub.ServerUpdating += version => OnUi(() =>
        {
            if (CurrentPage is ServerUpdateWaitViewModel) return;
            foreach (var dialog in Dialogs.ToList()) dialog.CancelCommand.Execute(null);
            _ = NavigateAsync(new ServerUpdateWaitViewModel(this, version));
        });
        session.Hub.ServerRestoring += file => OnUi(() =>
        {
            if (CurrentPage is ServerUpdateWaitViewModel) return;
            foreach (var dialog in Dialogs.ToList()) dialog.CancelCommand.Execute(null);
            _ = NavigateAsync(new ServerUpdateWaitViewModel(this, "", restoringFile: file));
        });
    }

    public Session Session { get; }
    public ObservableCollection<DialogViewModel> Dialogs { get; } = [];

    [ObservableProperty] public partial PageViewModel? CurrentPage { get; set; }
    /// <summary>İkinci monitördeki müşteri ekranının içeriği (ekran kapalıysa da güncellenir, maliyeti yok).</summary>
    public CustomerDisplayViewModel CustomerDisplay { get; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string? ToastMessage { get; set; }
    [ObservableProperty] public partial bool ToastIsError { get; set; }
    [ObservableProperty] public partial string Clock { get; set; } = DateTime.Now.ToString("HH:mm");

    private CancellationTokenSource? _toastCts;

    public static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public async Task NavigateAsync(PageViewModel page)
    {
        CurrentPage?.OnHidden();
        CurrentPage = page;
        CustomerDisplay.Attach(page);
        await RunAsync(page.OnShownAsync);
    }

    [ObservableProperty] public partial bool ToastIsWarning { get; set; }

    public async void Toast(string message, bool isError = false, int seconds = 4, bool isWarning = false)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        ToastMessage = message;
        ToastIsError = isError;
        ToastIsWarning = isWarning && !isError;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token);
            ToastMessage = null;
        }
        catch (TaskCanceledException) { }
    }

    [RelayCommand]
    private void CloseToast() => ToastMessage = null;

    /// <summary>İşlemi çalıştırır; hata olursa kullanıcıya anlaşılır mesaj gösterir.</summary>
    public async Task<bool> RunAsync(Func<Task> action)
    {
        IsBusy = true;
        try
        {
            await action();
            return true;
        }
        catch (ApiException ex)
        {
            if (ex.Status == System.Net.HttpStatusCode.Unauthorized && Session.User is not null)
            {
                await ShowMessageAsync("Oturum", ex.Message);
                await LogoutAsync();
            }
            else
            {
                await ShowMessageAsync("Uyarı", ex.Message);
            }
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Yetki gerektiren işlem: önce kişinin kendi yetkisiyle denenir; yetkisi yoksa yetkili kişinin PIN'i istenir
    /// ve işlem o PIN ile tekrarlanır (örn. garson iptal yaparken yöneticinin onayı).
    /// </summary>
    public async Task<bool> RunWithApprovalAsync(Func<string?, Task> action)
    {
        IsBusy = true;
        try
        {
            try
            {
                await action(null);
                return true;
            }
            catch (ApiException ex) when (ex.NeedsApproval)
            {
                IsBusy = false;
                var pin = await ShowAsync<string>(new PinDialogViewModel("Yönetici Onayı", ex.Message));
                if (pin is null) return false;
                IsBusy = true;
                await action(pin);
                return true;
            }
        }
        catch (ApiException ex)
        {
            await ShowMessageAsync("Uyarı", ex.Message);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<T?> ShowAsync<T>(DialogViewModel dialog)
    {
        var wasBusy = IsBusy;
        IsBusy = false;
        Dialogs.Add(dialog);
        try
        {
            return await dialog.Result is T value ? value : default;
        }
        finally
        {
            Dialogs.Remove(dialog);
            IsBusy = wasBusy;
        }
    }

    public Task ShowMessageAsync(string title, string message) => ShowAsync<object>(new MessageDialogViewModel(title, message, false));

    public async Task<bool> ConfirmAsync(string title, string message) =>
        await ShowAsync<bool?>(new MessageDialogViewModel(title, message, true)) == true;

    /// <summary>Kasa, rapor veya yönetim yetkisi olan ana menüyü görür; sadece sipariş alan garson doğrudan masalara gider.</summary>
    public bool UserHasHome =>
        Session.Can(Contracts.Permissions.TakePayment) || Session.Can(Contracts.Permissions.ViewReports) ||
        Session.Can(Contracts.Permissions.ManageMenu) || Session.Can(Contracts.Permissions.ManageSettings) ||
        Session.Can(Contracts.Permissions.ManageUsers);

    public Task GoHomeAsync() => NavigateAsync(
        Session.Config.TerminalType == Contracts.TerminalTypeDto.KitchenDisplay && CurrentPage is LoginViewModel ? new KitchenViewModel(this)
        : UserHasHome ? new HomeViewModel(this) : new FloorViewModel(this));

    /// <summary>
    /// Telefon çalıyor: sipariş alabilen herkesin ekranında arayan müşteri penceresi açılır
    /// (mutfak ekranı, giriş ekranı ve güncelleme sırasında açılmaz). Aynı arama ikinci kez açılmaz.
    /// </summary>
    public void ShowIncomingCall(Contracts.IncomingCallDto call)
    {
        if (Session.User is null || !Session.Can(Contracts.Permissions.TakeOrder)) return;
        if (CurrentPage is KitchenViewModel or LoginViewModel or ConnectViewModel or ProgressPageViewModel or ServerUpdateWaitViewModel) return;
        if (Dialogs.OfType<IncomingCallDialogViewModel>().Any(d => d.Call.CallId == call.CallId)) return;
        System.Media.SystemSounds.Asterisk.Play();
        _ = ShowAsync<object>(new IncomingCallDialogViewModel(this, call));
    }

    /// <summary>Dokunmatik ekranda Windows ekran klavyesi.</summary>
    [RelayCommand]
    private void ShowKeyboard()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("osk.exe") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Toast("Ekran klavyesi açılamadı.", isError: true); }
    }

    public async Task LogoutAsync()
    {
        await Session.Hub.StopAsync();
        Session.Api.SetToken(null);
        Session.User = null;
        Session.Menu = null;
        await NavigateAsync(new LoginViewModel(this));
    }

    public void Tick() => Clock = DateTime.Now.ToString("HH:mm");

    /// <summary>
    /// Bağlantı geri geldi: Ana PC bu arada güncellenmiş olabilir (güncelleme bildirimi kaçırıldıysa).
    /// Sürüm farklıysa bağlantı ekranına dönülür; program orada kendini günceller.
    /// </summary>
    private async Task CheckServerVersionAsync()
    {
        if (!ClientUpdater.CanSelfUpdate || CurrentPage is ProgressPageViewModel or ConnectViewModel) return;
        try
        {
            var info = await Session.Api.GetAsync<Contracts.ServerInfo>("/api/info");
            if (!ClientUpdater.NeedsUpdate(info.Version)) return;
            await Session.Hub.StopAsync();
            Session.Api.SetToken(null);
            Session.User = null;
            await NavigateAsync(new ConnectViewModel(this));
        }
        catch (ApiException) { /* tekrar bağlanınca yine denenir */ }
    }
}
