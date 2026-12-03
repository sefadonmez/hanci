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
    }

    /// <summary>
    /// Fiziksel klavye: rakamlar, virgül, Backspace ve Enter en üstteki pencereye (yoksa açık sayfaya) gider;
    /// Esc açık pencereyi kapatır. Bir metin kutusuna yazılırken klavyeye karışılmaz.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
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
