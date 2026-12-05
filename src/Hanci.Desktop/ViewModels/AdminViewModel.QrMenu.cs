using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;
using QRCoder;

namespace Hanci.Desktop.ViewModels;

/// <summary>Yönetim → QR Menü: GitHub deposu ayarları, yayınlama, QR kodu kaydetme/yazdırma.</summary>
public sealed partial class AdminViewModel
{
    public const int TabQrMenu = 9;

    [ObservableProperty] public partial bool QrAutoPublish { get; set; }
    [ObservableProperty] public partial string QrOwner { get; set; } = "";
    [ObservableProperty] public partial string QrRepo { get; set; } = "";
    [ObservableProperty] public partial string QrBranch { get; set; } = "main";
    [ObservableProperty] public partial string QrPublicUrl { get; set; } = "";
    [ObservableProperty] public partial bool QrHasToken { get; set; }
    [ObservableProperty] public partial string? QrStatus { get; set; }
    [ObservableProperty] public partial bool QrHasError { get; set; }
    [ObservableProperty] public partial ImageSource? QrImage { get; set; }

    /// <summary>Şifre kutusundan gelir; sadece kaydederken sunucuya gider, sonra silinir. Ekrana geri yazılmaz.</summary>
    public string QrNewToken { get; set; } = "";
    /// <summary>Anahtar kaydedilince şifre kutusu temizlensin diye görünüme haber verir.</summary>
    public event Action? QrTokenCleared;

    public string QrTokenStatus => QrHasToken ? "✔ Anahtar kayıtlı (güvenlik için gösterilmez)" : "Anahtar kayıtlı değil";

    partial void OnQrHasTokenChanged(bool value) => OnPropertyChanged(nameof(QrTokenStatus));
    partial void OnQrPublicUrlChanged(string value) => QrImage = MakeQr(value.Trim(), 12);

    private async Task LoadQrMenuAsync() => ApplyQr(await Api.GetAsync<QrMenuSettingsDto>("/api/admin/qr-menu"));

    private void ApplyQr(QrMenuSettingsDto s)
    {
        QrAutoPublish = s.AutoPublish;
        QrOwner = s.Owner;
        QrRepo = s.Repo;
        QrBranch = s.Branch;
        QrPublicUrl = s.PublicUrl;
        QrHasToken = s.HasToken;
        QrHasError = s.LastError is not null;
        QrStatus = s.LastError is { } err ? $"Son yayın HATALI: {err}"
            : s.LastPublishedAt is { } at ? $"Son yayın: {at.ToLocalTime():dd.MM.yyyy HH:mm}" + (s.AutoPublish ? " · menü değişince 1 dakika içinde kendiliğinden yayınlanır" : "")
            : "Henüz yayınlanmadı.";
    }

    private SaveQrMenuRequest QrRequest(string? token) => new(QrAutoPublish, QrOwner, QrRepo, QrBranch, QrPublicUrl, token);

    [RelayCommand]
    private Task SaveQrMenuAsync() => Shell.RunAsync(async () =>
    {
        var token = string.IsNullOrWhiteSpace(QrNewToken) ? null : QrNewToken.Trim();
        ApplyQr(await Api.PostAsync<QrMenuSettingsDto>("/api/admin/qr-menu", QrRequest(token)));
        QrNewToken = "";
        QrTokenCleared?.Invoke();
        Shell.Toast("QR menü ayarları kaydedildi.");
    });

    [RelayCommand]
    private Task DeleteQrTokenAsync() => Shell.RunAsync(async () =>
    {
        if (!await Shell.ConfirmAsync("Anahtarı Sil", "Kayıtlı GitHub anahtarı bu bilgisayardan silinsin mi? Menü artık otomatik yayınlanamaz.\n\nAnahtarı GitHub'dan da silmeniz önerilir (Settings → Developer settings → Personal access tokens).")) return;
        ApplyQr(await Api.PostAsync<QrMenuSettingsDto>("/api/admin/qr-menu", QrRequest("") with { AutoPublish = false }));
        Shell.Toast("Anahtar silindi.");
    });

    [RelayCommand]
    private Task PublishQrMenuAsync() => Shell.RunAsync(async () =>
    {
        try
        {
            var result = await Api.PostAsync<QrMenuPublishResult>("/api/admin/qr-menu/publish");
            Shell.Toast(result.Message);
        }
        finally { await LoadQrMenuAsync(); }
    });

    [RelayCommand]
    private Task ExportQrMenuAsync() => Shell.RunAsync(async () =>
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "index.html", Filter = "Web sayfası (*.html)|*.html", Title = "Menü sayfasını kaydet" };
        if (dialog.ShowDialog() != true) return;
        var page = await Api.GetAsync<QrMenuHtmlDto>("/api/admin/qr-menu/html");
        await File.WriteAllTextAsync(dialog.FileName, page.Html, new System.Text.UTF8Encoding(false));
        Shell.Toast("Menü sayfası kaydedildi. Çift tıklayıp tarayıcıda görebilirsiniz.");
    });

    [RelayCommand]
    private void SaveQrImage()
    {
        if (!QrUrlReady()) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "qr-menu.png", Filter = "PNG resmi (*.png)|*.png", Title = "QR kodunu kaydet" };
        if (dialog.ShowDialog() != true) return;
        File.WriteAllBytes(dialog.FileName, QrPng(QrPublicUrl.Trim(), 30));
        Shell.Toast("QR kodu kaydedildi.");
    }

    [RelayCommand]
    private void PrintQr()
    {
        if (!QrUrlReady()) return;
        var print = new PrintDialog();
        if (print.ShowDialog() != true) return;
        // A4'e ortalanmış masa kartı: restoran adı, QR, "Menü için okutun"
        var card = new StackPanel { Width = 480, Margin = new Thickness(40) };
        card.Children.Add(new TextBlock { Text = Session.RestaurantName, FontSize = 34, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        card.Children.Add(new Image { Source = MakeQr(QrPublicUrl.Trim(), 20), Width = 380, Height = 380, Margin = new Thickness(0, 24, 0, 16) });
        card.Children.Add(new TextBlock { Text = "Menü için telefonunuzun kamerasıyla okutun", FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center });
        card.Children.Add(new TextBlock { Text = QrPublicUrl.Trim(), FontSize = 14, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
        var size = new Size(print.PrintableAreaWidth, print.PrintableAreaHeight);
        var page = new Grid { Width = size.Width, Height = size.Height };
        page.Children.Add(new Border { Child = card, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 60, 0, 0) });
        page.Measure(size);
        page.Arrange(new Rect(size));
        page.UpdateLayout();
        print.PrintVisual(page, "Hancı QR Menü");
    }

    private bool QrUrlReady()
    {
        if (QrImage is not null) return true;
        Shell.Toast("Önce geçerli bir menü adresi girin (https:// ile başlayan).");
        return false;
    }

    private static byte[] QrPng(string url, int pixelsPerModule)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(pixelsPerModule);
    }

    private static ImageSource? MakeQr(string url, int pixelsPerModule)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(QrPng(url, pixelsPerModule));
        image.EndInit();
        image.Freeze();
        return image;
    }
}
