using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace Hanci.Desktop.Views;

/// <summary>İki bağlama aynı nesneyse true: seçili sekme/kategori vurgusu için.</summary>
public sealed class SameItemConverter : IMultiValueConverter
{
    public static readonly SameItemConverter Instance = new();
    public object Convert(object[] values, Type t, object? p, CultureInfo c) => values.Length == 2 && Equals(values[0], values[1]);
    public object[] ConvertBack(object value, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>"Normal" porsiyon adı gösterilmez, diğerleri parantez içinde: "(Yarım)".</summary>
public sealed class PortionTextConverter : IValueConverter
{
    public static readonly PortionTextConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is string s && s != "Normal" && s.Length > 0 ? $"({s})" : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Kalemin durum etiketi: "GÖNDERİLMEDİ", "İPTAL: sebep", "İKRAM", "ÖDENDİ".</summary>
public sealed class ItemBadgeConverter : IValueConverter
{
    public static readonly ItemBadgeConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        Contracts.CheckItemDto { Status: Contracts.CheckItemStatusDto.Cancelled } i => $"İPTAL: {i.Reason}",
        Contracts.CheckItemDto { IsComplimentary: true } i => $"İKRAM: {i.Reason}",
        Contracts.CheckItemDto { Status: Contracts.CheckItemStatusDto.Pending } => "GÖNDERİLMEDİ",
        Contracts.CheckItemDto i when i.PaidQuantity >= i.Quantity && i.Quantity > 0 => "ÖDENDİ",
        Contracts.CheckItemDto i when i.PaidQuantity > 0 => $"{i.PaidQuantity:0.##} adet ödendi",
        _ => "",
    };
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Sipariş tipi Türkçe.</summary>
public sealed class OrderTypeTextConverter : IValueConverter
{
    public static readonly OrderTypeTextConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value switch
    {
        Contracts.OrderTypeDto.Delivery => "Paket",
        Contracts.OrderTypeDto.TakeAway => "Gel-Al",
        _ => "Masa",
    };
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Sunucu adresini anlaşılır yazar: "Bu bilgisayar" veya "192.168.1.10".</summary>
public sealed class ServerAddressConverter : IValueConverter
{
    public static readonly ServerAddressConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) =>
        value is string s && Uri.TryCreate(s, UriKind.Absolute, out var uri)
            ? uri.IsLoopback ? "Bu bilgisayar" : $"Adres: {uri.Host}"
            : value ?? "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

// Görünümlerin kod tarafı: sadece InitializeComponent. Tüm mantık ViewModel'lerde.
public partial class ConnectView : UserControl { public ConnectView() => InitializeComponent(); }
public partial class LoginView : UserControl { public LoginView() => InitializeComponent(); }
public partial class HomeView : UserControl { public HomeView() => InitializeComponent(); }
public partial class FloorView : UserControl { public FloorView() => InitializeComponent(); }
public partial class OrderView : UserControl { public OrderView() => InitializeComponent(); }
public partial class PaymentView : UserControl { public PaymentView() => InitializeComponent(); }
public partial class CashView : UserControl { public CashView() => InitializeComponent(); }
public partial class ReportsView : UserControl { public ReportsView() => InitializeComponent(); }
public partial class KitchenView : UserControl { public KitchenView() => InitializeComponent(); }
public partial class ReservationsView : UserControl { public ReservationsView() => InitializeComponent(); }
public partial class CallsView : UserControl { public CallsView() => InitializeComponent(); }
public partial class StockView : UserControl { public StockView() => InitializeComponent(); }
public partial class AdminView : UserControl
{
    public AdminView()
    {
        InitializeComponent();
        // GitHub anahtarı: PasswordBox bağlanamaz; değeri sadece görünüm modeline iletilir, kayıttan sonra kutu temizlenir
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is ViewModels.AdminViewModel old) { old.QrTokenCleared -= ClearQrToken; old.PatronPasswordCleared -= ClearPatronPassword; old.TgTokenCleared -= ClearTgToken; old.OffsitePasswordsCleared -= ClearOffsitePasswords; }
            if (e.NewValue is ViewModels.AdminViewModel vm) { vm.QrTokenCleared += ClearQrToken; vm.PatronPasswordCleared += ClearPatronPassword; vm.TgTokenCleared += ClearTgToken; vm.OffsitePasswordsCleared += ClearOffsitePasswords; }
        };
    }

    private void ClearQrToken() => QrTokenBox.Clear();
    private void ClearTgToken() => TgTokenBox.Clear();
    private void ClearOffsitePasswords() { OffsitePasswordBox.Clear(); OffsitePasswordBox2.Clear(); SftpPasswordBox.Clear(); RestorePasswordBox.Clear(); }

    private void OffsitePasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is not ViewModels.AdminViewModel vm) return;
        vm.OffNewPassword = OffsitePasswordBox.Password;
        vm.OffNewPassword2 = OffsitePasswordBox2.Password;
    }

    private void SftpPasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.AdminViewModel vm) vm.OffNewSftpPassword = SftpPasswordBox.Password;
    }

    private void RestorePasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.AdminViewModel vm) vm.RestorePassword = RestorePasswordBox.Password;
    }

    private void TgTokenBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.AdminViewModel vm) vm.TgNewToken = TgTokenBox.Password;
    }
    private void ClearPatronPassword() { PatronPasswordBox.Clear(); PatronPasswordBox2.Clear(); }

    private void PatronPasswordBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is not ViewModels.AdminViewModel vm) return;
        vm.PatronNewPassword = PatronPasswordBox.Password;
        vm.PatronNewPassword2 = PatronPasswordBox2.Password;
    }

    private void QrTokenBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.AdminViewModel vm) vm.QrNewToken = QrTokenBox.Password;
    }
}
public partial class UpdateView : UserControl { public UpdateView() => InitializeComponent(); }
public partial class ProgressPageView : UserControl { public ProgressPageView() => InitializeComponent(); }

/// <summary>Pencere açılınca imleci bu kutuya koyar: v:FocusOnLoad.Enabled="True".</summary>
public static class FocusOnLoad
{
    public static readonly System.Windows.DependencyProperty EnabledProperty = System.Windows.DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(FocusOnLoad), new System.Windows.PropertyMetadata(false, OnChanged));

    public static bool GetEnabled(System.Windows.DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(System.Windows.DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    private static void OnChanged(System.Windows.DependencyObject d, System.Windows.DependencyPropertyChangedEventArgs e)
    {
        if (d is System.Windows.FrameworkElement fe && e.NewValue is true)
            fe.Loaded += (_, _) => fe.Dispatcher.BeginInvoke(() =>
            {
                fe.Focus();
                if (fe is TextBox tb) tb.CaretIndex = tb.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
    }
}

/// <summary>Paket siparişin durumu: "Hazırlanıyor" / "Yolda".</summary>
public sealed class DeliveryStateConverter : IValueConverter
{
    public static readonly DeliveryStateConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is Contracts.DeliveryDto d
        ? d.DispatchedAt is null ? "Hazırlanıyor" : $"🛵 Yolda{(d.CourierName is { } n ? " · " + n : "")}"
        : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public sealed class CashMovementTypeConverter : IValueConverter
{
    public static readonly CashMovementTypeConverter Instance = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is Hanci.Contracts.CashMovementTypeDto.In ? "Giriş" : "Çıkış";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}
