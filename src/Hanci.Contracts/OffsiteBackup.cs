namespace Hanci.Contracts;

// Yedek koruma (1.4.1): fidye yazılımı Ana PC'deki her şeyi şifreleyebilir. Yedeğin en az bir kopyası
// Ana PC'nin silemeyeceği / değiştiremeyeceği bir yerde olmalı: NAS (silme yetkisi olmayan hesap + anlık görüntü),
// bulut klasörü (eski sürümleri saklar) ve dönüşümlü USB disk (takılı değilken şifrelenemez).
// Dışarı giden her kopya yedek parolasıyla şifrelenir. Parolalar hiçbir ekrana geri gönderilmez.

/// <summary>Bir hedefin son durumu. Name: "USB / ikinci disk", "Bulut klasörü", "NAS (SFTP)".</summary>
public sealed record OffsiteTargetDto(string Name, string Where, DateTimeOffset? LastAt, string? LastError, string? LastFile);

/// <summary>Bilgisayarda bulunan bulut eşitleme klasörü (OneDrive, Google Drive, Yandex Disk, Dropbox).</summary>
public sealed record CloudFolderDto(string Provider, string Path);

/// <summary>
/// OnlyOnMainPc: ayarlar sadece Ana PC'nin başından değiştirilebilir (yedeği başka yere yönlendirmek için yönetici PIN'i yetmesin).
/// SftpCanDelete / SftpCanOverwrite: son bağlantı testinde NAS hesabı dosya silebildi / üzerine yazabildi mi (true ise korumasız).
/// </summary>
public sealed record OffsiteSettingsDto(
    bool HasPassword, string CloudFolder,
    bool SftpEnabled, string SftpHost, int SftpPort, string SftpUser, bool SftpHasPassword, string SftpFolder,
    string? SftpFingerprint, bool? SftpCanDelete, bool? SftpCanOverwrite, DateTimeOffset? SftpTestedAt,
    IReadOnlyList<OffsiteTargetDto> Targets, bool Busy, bool IsMainPc, IReadOnlyList<string> UsbRotation);

/// <summary>NewPassword / SftpPassword: null = değiştirme, dolu = yeni değer. Yedek parolası silinemez, sadece değiştirilir.</summary>
public sealed record SaveOffsiteRequest(string? NewPassword, string CloudFolder,
    bool SftpEnabled, string SftpHost, int SftpPort, string SftpUser, string? SftpPassword, string SftpFolder);

// ── Geri yükleme ───────────────────────────────────────────────────

/// <summary>Geri yüklenebilecek yedek dosyası. Source: "Ana PC", "USB / ikinci disk", "Bulut klasörü".</summary>
public sealed record RestoreCandidateDto(string Path, string Source, long SizeBytes, DateTimeOffset At, bool Encrypted);

/// <summary>CanRestore: kurulum programıyla kurulmuş Ana PC'nin başında. Last*: son geri yüklemenin sonucu.</summary>
public sealed record RestoreStatusDto(bool IsMainPc, bool CanRestore, bool Running, string? LastMessage, bool LastOk, DateTimeOffset? LastAt,
    IReadOnlyList<RestoreCandidateDto> Candidates);

/// <summary>Confirm: kullanıcı "GERİ YÜKLE" yazmalı (yanlışlıkla basılmasın).</summary>
public sealed record RestoreRequest(string Path, string? Password, string Confirm)
{
    public const string ConfirmText = "GERİ YÜKLE";
}
