using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>Yönetim → Telegram: gün kapanınca özet rapor patronun Telegram'ına gider.</summary>
public sealed partial class AdminViewModel
{
    public const int TabTelegram = 11;

    [ObservableProperty] public partial bool TgEnabled { get; set; }
    [ObservableProperty] public partial bool TgHasToken { get; set; }
    [ObservableProperty] public partial string? TgBotName { get; set; }
    [ObservableProperty] public partial string? TgStatus { get; set; }
    [ObservableProperty] public partial bool TgHasError { get; set; }
    public ObservableCollection<TelegramChatDto> TgChats { get; } = [];

    /// <summary>Şifre kutusundan gelir; sadece kaydederken sunucuya gider, sonra silinir.</summary>
    public string TgNewToken { get; set; } = "";
    public event Action? TgTokenCleared;

    public string TgTokenStatus => TgHasToken ? $"✔ Anahtar kayıtlı{(TgBotName is null ? "" : $" · bot: {TgBotName}")} (gösterilmez)" : "Anahtar kayıtlı değil";
    partial void OnTgHasTokenChanged(bool value) => OnPropertyChanged(nameof(TgTokenStatus));
    partial void OnTgBotNameChanged(string? value) => OnPropertyChanged(nameof(TgTokenStatus));

    private async Task LoadTelegramAsync() => ApplyTelegram(await Api.GetAsync<TelegramSettingsDto>("/api/admin/telegram"));

    private void ApplyTelegram(TelegramSettingsDto s)
    {
        TgEnabled = s.Enabled;
        TgHasToken = s.HasToken;
        TgBotName = s.BotName;
        TgChats.Clear();
        foreach (var c in s.Chats) TgChats.Add(c);
        TgHasError = s.LastError is not null;
        TgStatus = s.LastError is { } e ? $"Son gönderim HATALI: {e}"
            : s.LastSentAt is { } at ? $"Son gönderim: {at.ToLocalTime():dd.MM.yyyy HH:mm}"
            : s.Enabled ? "Açık. Gün kapanınca özet gönderilecek." : "Kapalı.";
    }

    [RelayCommand]
    private Task SaveTelegramAsync() => Shell.RunAsync(async () =>
    {
        var token = string.IsNullOrWhiteSpace(TgNewToken) ? null : TgNewToken.Trim();
        ApplyTelegram(await Api.PostAsync<TelegramSettingsDto>("/api/admin/telegram", new SaveTelegramRequest(TgEnabled, token, TgChats.ToList())));
        TgNewToken = "";
        TgTokenCleared?.Invoke();
        Shell.Toast("Telegram ayarları kaydedildi.");
    });

    [RelayCommand]
    private Task DeleteTelegramTokenAsync() => Shell.RunAsync(async () =>
    {
        if (!await Shell.ConfirmAsync("Anahtarı Sil", "Kayıtlı Telegram bot anahtarı silinsin mi? Gün sonu mesajı artık gönderilmez.\n\nBotu tamamen kapatmak için Telegram'da BotFather'a /revoke yazabilirsiniz.")) return;
        ApplyTelegram(await Api.PostAsync<TelegramSettingsDto>("/api/admin/telegram", new SaveTelegramRequest(false, "", TgChats.ToList())));
        Shell.Toast("Anahtar silindi.");
    });

    [RelayCommand]
    private Task FindTelegramChatsAsync() => Shell.RunAsync(async () =>
    {
        var r = await Api.PostAsync<TelegramFindChatsResult>("/api/admin/telegram/find-chats");
        var added = 0;
        foreach (var c in r.Chats.Where(c => TgChats.All(x => x.Id != c.Id))) { TgChats.Add(c); added++; }
        Shell.Toast(added > 0 ? $"{r.Message} Kaydet'e basmayı unutmayın." : r.Message, isWarning: r.Chats.Count == 0, seconds: 7);
    });

    [RelayCommand]
    private void RemoveTelegramChat(TelegramChatDto? chat)
    {
        if (chat is not null) TgChats.Remove(chat);
    }

    [RelayCommand]
    private Task TestTelegramAsync() => Shell.RunAsync(async () =>
    {
        try { Shell.Toast((await Api.PostAsync<MessageDto>("/api/admin/telegram/test")).Message); }
        finally { await LoadTelegramAsync(); }
    });
}
