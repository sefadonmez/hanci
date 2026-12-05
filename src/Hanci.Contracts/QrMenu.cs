namespace Hanci.Contracts;

// QR menü: menüden tek sayfalık statik bir web sayfası üretilir ve müşterinin GitHub deposuna yazılır.
// Sayfayı GitHub Pages veya Cloudflare Pages yayınlar; müşterinin telefonu Ana PC'ye hiç bağlanmaz.
// Gönderilen tek şey menü sayfasıdır (ürün adı, açıklama, fiyat). Erişim anahtarı yalnızca Ana PC'de,
// Windows'un şifrelemesiyle (DPAPI) saklanır ve hiçbir ekrana geri gönderilmez.

/// <summary>QR menü ayarları. Anahtar asla dönmez; sadece kayıtlı olup olmadığı (HasToken) bildirilir.</summary>
public sealed record QrMenuSettingsDto(
    bool AutoPublish,
    string Owner,
    string Repo,
    string Branch,
    string PublicUrl,
    bool HasToken,
    DateTimeOffset? LastPublishedAt,
    string? LastError);

/// <summary>Token: null = değiştirme, "" = sil, dolu = yeni anahtar.</summary>
public sealed record SaveQrMenuRequest(bool AutoPublish, string Owner, string Repo, string Branch, string PublicUrl, string? Token);

/// <summary>Unchanged: menü son yayından beri değişmemiş, gönderilmedi.</summary>
public sealed record QrMenuPublishResult(bool Published, bool Unchanged, string Message);

public sealed record QrMenuHtmlDto(string Html);
