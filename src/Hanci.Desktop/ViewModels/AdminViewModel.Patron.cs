using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Yönetim → Patron Sayfası: Tailscale üzerinden telefondan salt-okunur özet.</summary>
public sealed partial class AdminViewModel
{
    public const int TabPatron = 10;

    [ObservableProperty] public partial bool PatronEnabled { get; set; }
    [ObservableProperty] public partial bool PatronHasPassword { get; set; }
    [ObservableProperty] public partial string? PatronStatus { get; set; }
    [ObservableProperty] public partial bool PatronHasError { get; set; }
    [ObservableProperty] public partial string? PatronUrl { get; set; }
    [ObservableProperty] public partial string? PatronAltUrl { get; set; }
    [ObservableProperty] public partial ImageSource? PatronQr { get; set; }

    /// <summary>Şifre kutularından gelir; sadece kaydederken sunucuya gider, sonra silinir.</summary>
    public string PatronNewPassword { get; set; } = "";
    public string PatronNewPassword2 { get; set; } = "";
    public event Action? PatronPasswordCleared;

    public string PatronPasswordStatus => PatronHasPassword ? "✔ Şifre belirlendi (gösterilmez)" : "Şifre belirlenmedi";
    partial void OnPatronHasPasswordChanged(bool value) => OnPropertyChanged(nameof(PatronPasswordStatus));

    private async Task LoadPatronAsync() => ApplyPatron(await Api.GetAsync<PatronSettingsDto>("/api/admin/patron"));

    private void ApplyPatron(PatronSettingsDto s)
    {
        PatronEnabled = s.Enabled;
        PatronHasPassword = s.HasPassword;
        var ip = s.Addresses.FirstOrDefault();
        PatronUrl = ip is null ? null : $"http://{ip}:{s.Port}/patron";
        PatronAltUrl = ip is null || s.TailscaleName is null ? null : $"http://{s.TailscaleName}:{s.Port}/patron";
        PatronQr = s.Enabled && PatronUrl is not null ? QrImageOf(PatronUrl) : null;
        PatronHasError = s.FirewallError is not null || s.TailscaleFunnel || (s.Enabled && ip is null);
        PatronStatus = (s.TailscaleFunnel ? "DİKKAT: Tailscale Funnel açık, bilgisayarın bir kısmı internete açılmış. Kullanmıyorsanız kapatın: komut isteminde \"tailscale funnel reset\"." : null)
            ?? s.FirewallError
            ?? (s.Locked ? "Çok fazla hatalı şifre denendi: giriş 15 dakika kilitli. Siz denemediyseniz şifreyi değiştirin." : null)
            ?? (!s.Enabled ? "Kapalı. Patron sayfası için güvenlik duvarında hiçbir kapı açık değil."
                : ip is null ? "Açık, ama bu bilgisayarda Tailscale bağlı görünmüyor. Tailscale'i kurup giriş yapın."
                : "Açık. Telefonunuzda Tailscale açıkken sağdaki QR kodu okutun ya da adresi yazın.");
    }

    [RelayCommand]
    private Task SavePatronAsync() => Shell.RunAsync(async () =>
    {
        string? password = null;
        if (PatronNewPassword.Length > 0 || PatronNewPassword2.Length > 0)
        {
            if (PatronNewPassword != PatronNewPassword2) { Shell.Toast("İki şifre aynı değil.", isError: true); return; }
            password = PatronNewPassword;
        }
        ApplyPatron(await Api.PostAsync<PatronSettingsDto>("/api/admin/patron", new SavePatronRequest(PatronEnabled, password)));
        PatronNewPassword = PatronNewPassword2 = "";
        PatronPasswordCleared?.Invoke();
        Shell.Toast(PatronEnabled ? "Patron sayfası açık." : "Patron sayfası kapalı.");
    });

    [RelayCommand]
    private Task RefreshPatronAsync() => Shell.RunAsync(LoadPatronAsync);

    private static ImageSource QrImageOf(string text)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(QrPng(text, 10));
        image.EndInit();
        image.Freeze();
        return image;
    }
}
