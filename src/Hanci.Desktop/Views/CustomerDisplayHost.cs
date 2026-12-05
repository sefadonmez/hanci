using System.Windows;
using System.Windows.Media;
using Hanci.Desktop.Services;
using Hanci.Desktop.ViewModels;

namespace Hanci.Desktop.Views;

public partial class CustomerDisplayView : System.Windows.Controls.UserControl { public CustomerDisplayView() => InitializeComponent(); }

/// <summary>Müşteri ekranı penceresini ayara göre ikinci monitörde açar / kapatır.</summary>
public static class CustomerDisplayHost
{
    private static Window? _window;

    /// <summary>Ayarı uygular. Dönüş: açıldıysa null, açılamadıysa nedeni.</summary>
    public static string? Apply(ShellViewModel shell, Window owner)
    {
        var config = shell.Session.Config;
        shell.CustomerDisplay.ApplyConfig();
        Close();
        if (!config.CustomerDisplayEnabled) return null;

        var monitor = Monitors.Find(config.CustomerDisplayMonitor);
        if (monitor is null) return "İkinci ekran bulunamadı. Müşteri ekranını bilgisayara bağlayıp Windows'ta \"Genişlet\" seçin.";

        // Ekranın fiziksel pikselleri → WPF birimi (ana ekranın ölçeğine göre); sonra o ekranda tam ekran yapılır
        var dpi = VisualTreeHelper.GetDpi(owner);
        _window = new Window
        {
            Title = "Hancı Müşteri Ekranı",
            Content = new CustomerDisplayView { DataContext = shell.CustomerDisplay },
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = monitor.Bounds.Left / dpi.DpiScaleX,
            Top = monitor.Bounds.Top / dpi.DpiScaleY,
            Width = Math.Max(320, monitor.Bounds.Width / dpi.DpiScaleX),
            Height = Math.Max(240, monitor.Bounds.Height / dpi.DpiScaleY),
            Background = Brushes.Black,
            Owner = owner, // ana pencereyle birlikte kapanır
        };
        _window.Show();
        _window.WindowState = WindowState.Maximized;
        return null;
    }

    public static void Close()
    {
        _window?.Close();
        _window = null;
    }
}
