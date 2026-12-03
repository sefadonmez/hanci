using CommunityToolkit.Mvvm.ComponentModel;
using Hanci.Contracts;

namespace Hanci.Desktop.Services;

/// <summary>Uygulama geneli durum: bağlantı, giriş yapan kişi, menü önbelleği.</summary>
public sealed partial class Session : ObservableObject
{
    public LocalConfig Config { get; } = LocalConfig.Load();
    public ApiClient Api { get; } = new();
    public HubClient Hub { get; } = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowOffline))] public partial UserInfo? User { get; set; }
    [ObservableProperty] public partial string RestaurantName { get; set; } = "Hancı";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowOffline))] public partial bool IsOnline { get; set; }

    /// <summary>
    /// Anlık bildirim bağlantısı giriş yapınca kurulur. Giriş ve bağlantı ekranlarında uyarı gösterilmez
    /// (orada sunucuya zaten doğrudan istek atılıyor; ulaşılamazsa o ekran kendi mesajını verir).
    /// </summary>
    public bool ShowOffline => User is not null && !IsOnline;
    [ObservableProperty] public partial MenuDto? Menu { get; set; }

    public bool Can(string permission) => User?.Permissions.Contains(permission) == true;

    public async Task<MenuDto> GetMenuAsync(bool refresh = false)
    {
        if (Menu is null || refresh) Menu = await Api.GetAsync<MenuDto>("/api/menu");
        return Menu;
    }
}
