using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

/// <summary>
/// Sadece PIN ile giriş: PIN personeli tanımlar (isim listesi gösterilmez).
/// Kasa/rapor/yönetim yetkisi olan ana menüye, garson doğrudan masalara gider.
/// </summary>
public sealed partial class LoginViewModel(ShellViewModel shell) : PageViewModel(shell), IKeypadTarget
{
    public void TypeKey(string key) { if (key != ",") Key(key); }
    public void EraseKey() => Backspace();
    public void Submit() { if (!Shell.IsBusy) LoginCommand.Execute(null); }

    [ObservableProperty] public partial string Pin { get; set; } = "";
    [ObservableProperty] public partial string? Error { get; set; }

    public string Version => $"Hancı {ClientUpdater.CurrentVersion}";
    public string Masked => Pin.Length == 0 ? "" : new string('●', Pin.Length);
    partial void OnPinChanged(string value) => OnPropertyChanged(nameof(Masked));

    [RelayCommand]
    private void Key(string key)
    {
        if (Pin.Length >= 6) return;
        Pin += key;
        Error = null;
    }

    [RelayCommand] private void Backspace() => Pin = Pin.Length > 0 ? Pin[..^1] : "";
    [RelayCommand] private void ClearPin() { Pin = ""; Error = null; }

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (Pin.Length < 4) { Error = "PIN en az 4 hane."; return; }

        try
        {
            Shell.IsBusy = true;
            // Bu ekranda beklerken Ana PC güncellenmiş olabilir: eski sürümle giriş yapılmasın
            if (ClientUpdater.CanSelfUpdate && ClientUpdater.NeedsUpdate((await Api.GetAsync<ServerInfo>("/api/info")).Version))
            {
                Pin = "";
                await Shell.NavigateAsync(new ConnectViewModel(Shell));
                return;
            }
            var response = await Api.PostAsync<LoginResponse>("/api/auth/login", new LoginRequest(Pin));
            Api.SetToken(response.Token);
            Session.User = response.User;
            try { await Session.Hub.StartAsync(Api.BaseUrl!, response.Token); }
            catch (Exception) { Shell.Toast("Anlık bildirim bağlantısı kurulamadı; ekranlar elle yenilenmeli.", isError: true); }
            await Shell.GoHomeAsync();
            if (response.UsesDefaultPin)
                Shell.Toast("⚠ Güvenlik: Kurulumla gelen PIN (1234) hâlâ kullanılıyor. Yönetim > Personel ekranından değiştirin.", seconds: 10, isWarning: true);
        }
        catch (Services.ApiException ex)
        {
            Error = ex.Message;
            Pin = "";
        }
        finally
        {
            Shell.IsBusy = false;
        }
    }

    /// <summary>Mesai: PIN ile işe giriş / çıkış (oturum açmadan).</summary>
    [RelayCommand]
    private async Task ClockAsync()
    {
        var pin = await Shell.ShowAsync<string>(new PinDialogViewModel("Mesai Giriş / Çıkış", "PIN'inizi girin. Mesainiz açıksa kapatılır, kapalıysa başlatılır."));
        if (pin is null) return;
        await Shell.RunAsync(async () =>
        {
            var r = await Api.PostAsync<ShiftClockResponse>("/api/shifts/clock", new ShiftClockRequest(pin));
            var at = r.At.ToLocalTime().ToString("HH:mm");
            await Shell.ShowMessageAsync("Mesai", r.Started
                ? $"{r.FullName}: mesai başladı ({at}). İyi çalışmalar!"
                : $"{r.FullName}: mesai bitti ({at})." + (r.Worked is { } w ? $"\nBugün çalışılan: {(int)w.TotalHours} sa {w.Minutes} dk" : ""));
        });
    }

    [RelayCommand] private Task ChangeServerAsync() => Shell.NavigateAsync(new ConnectViewModel(Shell, autoConnect: false));
}
