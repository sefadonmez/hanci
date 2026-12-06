using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Hanci.Desktop.ViewModels;

namespace Hanci.Desktop;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(15) };

    public MainWindow()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => (DataContext as ShellViewModel)?.Tick();
        _clock.Start();
        // Bu bilgisayarın seçimi (tam ekran / pencere) pencere açılmadan uygulanır: titreme olmasın
        SourceInitialized += (_, _) => ApplyFullScreen(DataContext is ShellViewModel s ? !s.Session.Config.Windowed : true, save: false);
    }

    private bool IsFullScreen => WindowStyle == WindowStyle.None;

    /// <summary>
    /// Tam ekran: çerçevesiz ve büyütülmüş pencere görev çubuğunu da kaplar. Pencere: normal başlık çubuğuyla, ekranı doldurur.
    /// (Çerçeve değişince Windows büyütülmüş boyutu yeniden hesaplasın diye önce Normal'e alınır.)
    /// </summary>
    private void ApplyFullScreen(bool on, bool save = true)
    {
        WindowState = WindowState.Normal;
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = WindowState.Maximized;
        FullScreenButton.Content = on ? "\uE73F" : "\uE740";
        FullScreenButton.ToolTip = on ? "Pencere görünümüne geç (F11)" : "Tam ekran (F11)";
        if (save && DataContext is ShellViewModel shell)
        {
            shell.Session.Config.Windowed = !on;
            shell.Session.Config.Save();
        }
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnToggleFullScreen(object sender, RoutedEventArgs e) => ApplyFullScreen(!IsFullScreen);

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell && !await shell.ConfirmAsync("Hancı'yı Kapat",
                "Program kapatılsın mı?\n\nAçık hesaplar ve siparişler Ana PC'de kayıtlı kalır; programı tekrar açınca kaldığınız yerden devam edersiniz.")) return;
        Close();
    }

    /// <summary>
    /// Fiziksel klavye: rakamlar, virgül, Backspace ve Enter en üstteki pencereye (yoksa açık sayfaya) gider;
    /// Esc açık pencereyi kapatır. Bir metin kutusuna yazılırken klavyeye karışılmaz.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ApplyFullScreen(!IsFullScreen);
            e.Handled = true;
            return;
        }
        if (DataContext is not ShellViewModel shell || shell.IsBusy) return;
        object? target = shell.Dialogs.Count > 0 ? shell.Dialogs[^1] : shell.CurrentPage;

        if (e.Key == Key.Escape && target is DialogViewModel dialog)
        {
            dialog.CancelCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var focused = Keyboard.FocusedElement;
        var typingText = focused is TextBoxBase or PasswordBox || focused is ComboBox { IsEditable: true };

        if (e.Key == Key.Enter && target is ISubmitTarget submit)
        {
            // Çok satırlı metin kutusunda Enter yeni satırdır.
            if (focused is TextBox { AcceptsReturn: true }) return;
            // Klavyeyle bir düğmeye odaklanılmışsa Enter o düğmeye basar.
            if (focused is ButtonBase) return;
            submit.Submit();
            e.Handled = true;
            return;
        }

        if (typingText || target is not IKeypadTarget keypad) return;

        var key = e.Key switch
        {
            >= Key.D0 and <= Key.D9 when Keyboard.Modifiers == ModifierKeys.None => ((int)(e.Key - Key.D0)).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((int)(e.Key - Key.NumPad0)).ToString(),
            Key.OemComma or Key.OemPeriod or Key.Decimal => ",",
            _ => null,
        };
        if (key is not null)
        {
            keypad.TypeKey(key);
            e.Handled = true;
        }
        else if (e.Key == Key.Back)
        {
            keypad.EraseKey();
            e.Handled = true;
        }
    }
}
