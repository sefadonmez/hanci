namespace Hanci.Contracts;

// Telegram (1.4): gün kapanınca özet rapor patronun Telegram'ına gönderilir.
// Hancı Telegram'a yalnızca mesaj GÖNDERİR; Telegram'dan komut almaz, dışarıdan bağlantı kabul etmez.
// Bot anahtarı yalnızca Ana PC'de, Windows şifrelemesiyle (DPAPI) saklanır ve hiçbir ekrana geri gönderilmez.

public sealed record TelegramChatDto(long Id, string Name);

/// <summary>Anahtar asla dönmez; sadece kayıtlı olup olmadığı (HasToken) ve botun adı bildirilir.</summary>
public sealed record TelegramSettingsDto(bool Enabled, bool HasToken, string? BotName, IReadOnlyList<TelegramChatDto> Chats,
    DateTimeOffset? LastSentAt, string? LastError);

/// <summary>Token: null = değiştirme, "" = sil, dolu = yeni anahtar.</summary>
public sealed record SaveTelegramRequest(bool Enabled, string? Token, IReadOnlyList<TelegramChatDto> Chats);

public sealed record TelegramFindChatsResult(IReadOnlyList<TelegramChatDto> Chats, string Message);
