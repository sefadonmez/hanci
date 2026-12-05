using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

/// <summary>Yönetim → Yazıcı ve Cihazlar → Müşteri ekranı. Ayar bu bilgisayara özeldir (client.json).</summary>
public sealed partial class AdminViewModel
{
    public ObservableCollection<Option<string?>> CdMonitorOptions { get; } = [];
    [ObservableProperty] public partial bool CdEnabled { get; set; }
    [ObservableProperty] public partial string? CdMonitor { get; set; }
    [ObservableProperty] public partial string? CdMessage { get; set; }
    [ObservableProperty] public partial string? CdImage { get; set; }
    [ObservableProperty] public partial string? CdStatus { get; set; }

    private void LoadCustomerDisplay()
    {
        var c = Session.Config;
        RefreshMonitors();
        CdEnabled = c.CustomerDisplayEnabled;
        CdMonitor = CdMonitorOptions.Any(o => o.Value == c.CustomerDisplayMonitor) ? c.CustomerDisplayMonitor : null;
        CdMessage = c.CustomerDisplayMessage;
        CdImage = c.CustomerDisplayImage;
    }

    [RelayCommand]
    private void RefreshMonitors()
    {
        var selected = CdMonitor;
        CdMonitorOptions.Clear();
        CdMonitorOptions.Add(new(null, "Otomatik (ana ekran dışındaki ilk ekran)"));
        var monitors = Monitors.All();
        foreach (var m in monitors.Where(m => !m.IsPrimary)) CdMonitorOptions.Add(new(m.DeviceName, m.Text));
        CdMonitor = CdMonitorOptions.Any(o => o.Value == selected) ? selected : null;
        CdStatus = monitors.Count > 1 ? $"{monitors.Count} ekran bağlı." : "Şu an tek ekran bağlı. Müşteri ekranını takıp Windows'ta \"Ekranları genişlet\" seçin, sonra \"Ekranları Yenile\"ye basın.";
    }

    [RelayCommand]
    private void ChooseCdImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Resim (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg", Title = "Müşteri ekranı resmi (logo veya kampanya görseli)" };
        if (dialog.ShowDialog() == true) CdImage = dialog.FileName;
    }

    [RelayCommand] private void ClearCdImage() => CdImage = null;

    [RelayCommand]
    private void SaveCustomerDisplay()
    {
        var c = Session.Config;
        c.CustomerDisplayEnabled = CdEnabled;
        c.CustomerDisplayMonitor = CdMonitor;
        c.CustomerDisplayMessage = string.IsNullOrWhiteSpace(CdMessage) ? null : CdMessage.Trim();
        c.CustomerDisplayImage = string.IsNullOrWhiteSpace(CdImage) ? null : CdImage;
        c.Save();
        var problem = Application.Current.MainWindow is { } owner ? Views.CustomerDisplayHost.Apply(Shell, owner) : null;
        if (problem is not null) Shell.Toast(problem, isWarning: true, seconds: 8);
        else Shell.Toast(CdEnabled ? "Müşteri ekranı açıldı." : "Müşteri ekranı kapatıldı.");
    }
}
