using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Hanci.Desktop.Services;
using Hanci.Desktop.ViewModels;

namespace Hanci.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Türkçe sayı/tarih biçimi (1.234,56 ₺) tüm ekranlarda
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        CultureInfo.DefaultThreadCurrentCulture = tr;
        CultureInfo.DefaultThreadCurrentUICulture = tr;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(tr.IetfLanguageTag)));

        DispatcherUnhandledException += OnUnhandled;

        var shell = new ShellViewModel(new Session());
        var window = new MainWindow { DataContext = shell };
        MainWindow = window;
        window.Show();
        // Müşteri ekranı (bu bilgisayarda açıksa); ekran takılı değilse sessizce geçilir, ayardan tekrar denenebilir
        Views.CustomerDisplayHost.Apply(shell, window);
        await shell.NavigateAsync(new ConnectViewModel(shell));
    }

    /// <summary>Beklenmeyen hata programı kapatmasın: kaydet, kullanıcıya göster, devam et.</summary>
    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try
        {
            var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hanci", "hata.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            File.AppendAllText(log, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e.Exception}\n\n");
        }
        catch (IOException) { }

        var message = e.Exception is ApiException api ? api.Message : $"Beklenmeyen hata: {e.Exception.Message}";
        if (MainWindow?.DataContext is ShellViewModel shell) shell.Toast(message, isError: true, seconds: 8);
        else MessageBox.Show(message, "Hancı", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
