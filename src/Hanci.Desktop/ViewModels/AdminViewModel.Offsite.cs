using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;

namespace Hanci.Desktop.ViewModels;

/// <summary>
/// Yönetim → Yedek Koruma: yedek parolası, bulut klasörü, NAS (SFTP), USB dönüşümü ve yedekten geri yükleme.
/// Değişiklik ve geri yükleme sadece Ana PC'nin başından yapılabilir; diğer cihazlar durumu görür.
/// </summary>
public sealed partial class AdminViewModel
{
    public const int TabOffsite = 13;

    [ObservableProperty] public partial bool OffIsMainPc { get; set; }
    [ObservableProperty] public partial bool OffHasPassword { get; set; }
    [ObservableProperty] public partial string OffCloudFolder { get; set; } = "";
    [ObservableProperty] public partial bool OffSftpEnabled { get; set; }
    [ObservableProperty] public partial string OffSftpHost { get; set; } = "";
    [ObservableProperty] public partial string OffSftpPort { get; set; } = "22";
    [ObservableProperty] public partial string OffSftpUser { get; set; } = "";
    [ObservableProperty] public partial bool OffSftpHasPassword { get; set; }
    [ObservableProperty] public partial string OffSftpFolder { get; set; } = "/HanciYedek";
    [ObservableProperty] public partial string? OffSftpStatus { get; set; }
    [ObservableProperty] public partial bool OffSftpBad { get; set; }
    [ObservableProperty] public partial string? OffUsbRotation { get; set; }
    public ObservableCollection<OffsiteTargetDto> OffTargets { get; } = [];
    public ObservableCollection<CloudFolderDto> OffCloudFolders { get; } = [];

    /// <summary>Şifre kutularından gelir; sadece kaydederken sunucuya gider, sonra silinir.</summary>
    public string OffNewPassword { get; set; } = "";
    public string OffNewPassword2 { get; set; } = "";
    public string OffNewSftpPassword { get; set; } = "";
    public string RestorePassword { get; set; } = "";
    public event Action? OffsitePasswordsCleared;

    public string OffPasswordStatus => OffHasPassword
        ? "✔ Yedek parolası kayıtlı (gösterilmez). Değiştirmek için yenisini iki kez yazın."
        : "Yedek parolası yok: USB'ye şifresiz gider, bulut ve NAS kapalı kalır.";
    partial void OnOffHasPasswordChanged(bool value) => OnPropertyChanged(nameof(OffPasswordStatus));
    public string OffSftpPasswordStatus => OffSftpHasPassword ? "✔ NAS şifresi kayıtlı (gösterilmez)" : "NAS şifresi kayıtlı değil";
    partial void OnOffSftpHasPasswordChanged(bool value) => OnPropertyChanged(nameof(OffSftpPasswordStatus));

    // ── Geri yükleme ──
    [ObservableProperty] public partial bool RestoreCanRun { get; set; }
    [ObservableProperty] public partial string? RestoreStatus { get; set; }
    [ObservableProperty] public partial bool RestoreLastFailed { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RestoreSelectedText))] public partial RestoreCandidateDto? RestoreSelected { get; set; }
    [ObservableProperty] public partial string RestoreConfirm { get; set; } = "";
    public ObservableCollection<RestoreCandidateDto> RestoreCandidates { get; } = [];
    public string RestoreSelectedText => RestoreSelected is { } r
        ? $"{System.IO.Path.GetFileName(r.Path)} · {r.Source} · {r.At.ToLocalTime():dd.MM.yyyy HH:mm} · {r.SizeBytes / 1024.0 / 1024.0:N1} MB{(r.Encrypted ? " · şifreli (parola gerekir)" : "")}"
        : "Listeden bir yedek seçin veya \"Dosya Seç\" ile USB / başka klasördeki yedeği bulun.";

    private async Task LoadOffsiteAsync()
    {
        ApplyOffsite(await Api.GetAsync<OffsiteSettingsDto>("/api/admin/offsite"));
        await LoadRestoreAsync();
    }

    private void ApplyOffsite(OffsiteSettingsDto s)
    {
        OffIsMainPc = s.IsMainPc;
        OffHasPassword = s.HasPassword;
        OffCloudFolder = s.CloudFolder;
        OffSftpEnabled = s.SftpEnabled;
        OffSftpHost = s.SftpHost;
        OffSftpPort = s.SftpPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        OffSftpUser = s.SftpUser;
        OffSftpHasPassword = s.SftpHasPassword;
        OffSftpFolder = s.SftpFolder;
        OffSftpBad = s.SftpCanDelete == true;
        OffSftpStatus = s.SftpTestedAt is not { } at ? (s.SftpEnabled ? "Bağlantı henüz test edilmedi: \"Bağlantıyı Test Et\"e basın (test edilmeden NAS'a yedek gönderilmez)." : null)
            : OffSftpBad ? $"⚠ Son test ({at.ToLocalTime():dd.MM.yyyy HH:mm}): bu hesap dosya SİLEBİLİYOR. NAS'ta silme iznini kaldırın (rehber aşağıda)."
            : s.SftpCanOverwrite == true ? $"✔ Son test ({at.ToLocalTime():dd.MM.yyyy HH:mm}): hesap dosya silemiyor. ℹ Üzerine yazabiliyor: NAS'ta anlık görüntüyü mutlaka açın. NAS kimliği: {s.SftpFingerprint}"
            : $"✔ Son test ({at.ToLocalTime():dd.MM.yyyy HH:mm}): hesap dosya silemiyor ve üzerine yazamıyor. NAS kimliği: {s.SftpFingerprint}";
        OffTargets.Clear();
        foreach (var t in s.Targets) OffTargets.Add(t);
        OffUsbRotation = s.UsbRotation.Count == 0 ? null : "USB diskler: " + string.Join(" | ", s.UsbRotation);
    }

    private async Task LoadRestoreAsync()
    {
        var r = await Api.GetAsync<RestoreStatusDto>("/api/admin/restore");
        RestoreCanRun = r.CanRestore && !r.Running;
        RestoreLastFailed = r.LastMessage is not null && !r.LastOk;
        RestoreStatus = !r.IsMainPc ? "Geri yükleme sadece Ana PC'nin başından yapılabilir."
            : !r.CanRestore ? "Geri yükleme sadece kurulum programıyla kurulmuş Ana PC'de yapılabilir."
            : r.Running ? "Geri yükleme sürüyor..."
            : r.LastMessage is { } m ? $"Son geri yükleme ({r.LastAt?.ToLocalTime():dd.MM.yyyy HH:mm}): {m}" : null;
        var selected = RestoreSelected?.Path;
        RestoreCandidates.Clear();
        foreach (var c in r.Candidates) RestoreCandidates.Add(c);
        RestoreSelected = RestoreCandidates.FirstOrDefault(c => c.Path == selected);
    }

    private void ClearOffsitePasswords()
    {
        OffNewPassword = OffNewPassword2 = OffNewSftpPassword = "";
        OffsitePasswordsCleared?.Invoke();
    }

    [RelayCommand]
    private Task SaveOffsiteAsync() => Shell.RunAsync(async () =>
    {
        if (OffNewPassword.Length > 0 || OffNewPassword2.Length > 0)
        {
            if (OffNewPassword != OffNewPassword2) { Shell.Toast("Yedek parolası iki kutuda aynı değil.", isWarning: true); return; }
            if (!await Shell.ConfirmAsync("Yedek Parolası",
                    "Bu parolayı şimdi bir kâğıda yazıp Ana PC'den ayrı bir yerde saklayın.\n\n" +
                    "Ana PC bozulur, çalınır veya fidye yazılımı bulaşırsa yedeği açmanın TEK yolu bu paroladır. " +
                    "Parola kaybolursa şifreli yedekler hiçbir şekilde açılamaz.\n\n" +
                    (OffHasPassword ? "Eski yedekler eski parolayla açılır; yenileri bu parolayla şifrelenir.\n\n" : "") +
                    "Parolayı not ettiniz mi?")) return;
        }
        if (!int.TryParse(OffSftpPort, out var port)) { Shell.Toast("Port bir sayı olmalı (SFTP genelde 22).", isWarning: true); return; }
        var request = new SaveOffsiteRequest(OffNewPassword.Length > 0 ? OffNewPassword : null, OffCloudFolder,
            OffSftpEnabled, OffSftpHost, port, OffSftpUser, OffNewSftpPassword.Length > 0 ? OffNewSftpPassword : null, OffSftpFolder);
        ApplyOffsite(await Api.PostAsync<OffsiteSettingsDto>("/api/admin/offsite", request));
        ClearOffsitePasswords();
        Shell.Toast("Yedek koruma ayarları kaydedildi. Bir sonraki yedekte gönderilir (hemen denemek için Ayarlar'dan \"Şimdi Yedekle\").");
    });

    [RelayCommand]
    private Task FindCloudFoldersAsync() => Shell.RunAsync(async () =>
    {
        OffCloudFolders.Clear();
        foreach (var f in await Api.GetAsync<List<CloudFolderDto>>("/api/admin/offsite/cloud-folders")) OffCloudFolders.Add(f);
        if (OffCloudFolders.Count == 0)
            await Shell.ShowMessageAsync("Bulut Klasörü",
                "Bu bilgisayarda OneDrive, Google Drive, Yandex Disk veya Dropbox klasörü bulunamadı.\n\n" +
                "Önce bulut programını kurup hesabınızla giriş yapın. Google Drive'da Ayarlar > \"Dosyaları yansıt\" seçilmeli " +
                "(\"akış\" modunda klasör sanal G: sürücüsündedir ve Hancı servisi onu göremez).");
    });

    [RelayCommand]
    private void UseCloudFolder(CloudFolderDto? folder)
    {
        if (folder is null) return;
        OffCloudFolder = folder.Path;
        OffCloudFolders.Clear();
        Shell.Toast("Klasör seçildi. Kaydet'e basmayı unutmayın.");
    }

    [RelayCommand]
    private Task TestSftpAsync() => Shell.RunAsync(async () =>
    {
        try
        {
            var r = await Api.PostAsync<MessageDto>("/api/admin/offsite/test-sftp");
            await Shell.ShowMessageAsync("NAS Bağlantı Testi", r.Message);
        }
        finally { ApplyOffsite(await Api.GetAsync<OffsiteSettingsDto>("/api/admin/offsite")); }
    });

    [RelayCommand]
    private Task ResetSftpFingerprintAsync() => Shell.RunAsync(async () =>
    {
        if (!await Shell.ConfirmAsync("NAS Kimliğini Sıfırla",
                "Sadece NAS'ı siz değiştirdiyseniz veya sıfırladıysanız yapın.\n\nNAS'a dokunmadığınız hâlde kimlik değiştiyse ağda araya giren biri olabilir: sıfırlamayın, NAS'ı kontrol edin.\n\nSıfırlansın mı?")) return;
        await Api.PostAsync("/api/admin/offsite/reset-fingerprint");
        ApplyOffsite(await Api.GetAsync<OffsiteSettingsDto>("/api/admin/offsite"));
        Shell.Toast("Kimlik sıfırlandı. Şimdi \"Bağlantıyı Test Et\"e basın.");
    });

    [RelayCommand]
    private Task RefreshRestoreAsync() => Shell.RunAsync(LoadRestoreAsync);

    [RelayCommand]
    private void BrowseRestoreFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Geri yüklenecek yedeği seçin",
            Filter = "Hancı yedeği (*.backup;*.hyedek)|*.backup;*.hyedek",
        };
        if (dialog.ShowDialog() != true) return;
        var info = new System.IO.FileInfo(dialog.FileName);
        var candidate = new RestoreCandidateDto(info.FullName, "Seçilen dosya", info.Length, new DateTimeOffset(info.LastWriteTimeUtc),
            info.Extension.Equals(".hyedek", StringComparison.OrdinalIgnoreCase));
        RestoreCandidates.Insert(0, candidate);
        RestoreSelected = candidate;
    }

    [RelayCommand]
    private Task RestoreAsync() => Shell.RunAsync(async () =>
    {
        if (RestoreSelected is not { } r) { Shell.Toast("Önce geri yüklenecek yedeği seçin.", isWarning: true); return; }
        if (RestoreConfirm.Trim() != RestoreRequest.ConfirmText) { Shell.Toast($"Onay için kutuya \"{RestoreRequest.ConfirmText}\" yazın.", isWarning: true); return; }
        if (!await Shell.ConfirmAsync("Yedekten Geri Yükle",
                $"Tüm veriler {r.At.ToLocalTime():dd.MM.yyyy HH:mm} tarihindeki hâline dönecek.\n\n" +
                "Bu tarihten sonraki satışlar, hesaplar ve değişiklikler bu yedekte yoktur. Şu anki verinin güvenlik yedeği önce alınır " +
                "(Ana PC yedek klasöründe kalır).\n\nHancı birkaç dakika kapalı kalacak; tüm cihazlar bekleme ekranına geçer. Devam edilsin mi?")) return;
        var message = (await Api.PostAsync<MessageDto>("/api/admin/restore", new RestoreRequest(r.Path, RestorePassword.Length > 0 ? RestorePassword : null, RestoreConfirm.Trim()))).Message;
        RestorePassword = "";
        RestoreConfirm = "";
        OffsitePasswordsCleared?.Invoke();
        Shell.Toast(message, seconds: 10);
    });
}
