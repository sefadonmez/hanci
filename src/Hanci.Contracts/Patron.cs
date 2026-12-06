namespace Hanci.Contracts;

// ── Patron sayfası (1.4): Tailscale üzerinden, telefondan salt-okunur özet ──

/// <summary>
/// Addresses: Ana PC'nin Tailscale adresleri (boşsa Tailscale kurulu/bağlı değil).
/// TailscaleName: Tailscale'deki adı (MagicDNS); kapalıysa null. TailscaleFunnel: Funnel açık (bilgisayar internete açılmış).
/// FirewallError: güvenlik duvarı kuralı açılamadıysa nedeni.
/// </summary>
public sealed record PatronSettingsDto(bool Enabled, bool HasPassword, int Port, IReadOnlyList<string> Addresses, string? TailscaleName,
    string? FirewallError, bool Locked, bool TailscaleFunnel = false);

/// <summary>Password: null = değiştirme. En az 8 karakter.</summary>
public sealed record SavePatronRequest(bool Enabled, string? Password);
