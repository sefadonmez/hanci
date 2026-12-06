using System.IO;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

/// <summary>Tam ekran bekleme sayfası (güncelleme sırasında): başlık, açıklama, ilerleme, hata ve düğmeler.</summary>
public abstract partial class ProgressPageViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    [ObservableProperty] public partial string Heading { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";
    /// <summary>null: süresi bilinmeyen işlem (dönen çubuk).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsIndeterminate), nameof(PercentValue))] public partial int? Percent { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }
    [ObservableProperty] public partial bool CanRetry { get; set; }
    [ObservableProperty] public partial bool CanSkip { get; set; }

    public bool IsIndeterminate => Percent is null;
    public int PercentValue => Percent ?? 0;
    public virtual string SkipText => "Güncellemeden devam et";

    [RelayCommand] private Task RetryAsync() => OnRetryAsync();
    [RelayCommand] private Task SkipAsync() => OnSkipAsync();
    protected virtual Task OnRetryAsync() => Task.CompletedTask;
    protected virtual Task OnSkipAsync() => Task.CompletedTask;
}

/// <summary>Ana PC yeni sürüme geçmiş: bu bilgisayardaki program da güncellenir ve kendini yeniden açar.</summary>
public sealed partial class ClientUpdateViewModel(ShellViewModel shell, ServerInfo info) : ProgressPageViewModel(shell)
{
    public override string SkipText => "Bu sefer güncellemeden devam et";

    public override Task OnShownAsync() => RunAsync();

    protected override Task OnRetryAsync() => RunAsync();

    // Sürüm farkıyla devam: bazı ekranlar hata verebilir, ama servis durmasın
    protected override Task OnSkipAsync() => Shell.NavigateAsync(new ConnectViewModel(Shell, autoConnect: true, skipUpdate: true));

    private async Task RunAsync()
    {
        Heading = "Program güncelleniyor";
        Message = $"Ana PC yeni sürüme geçti (Hancı {info.Version}). Bu bilgisayardaki program da güncelleniyor; "
                  + "birkaç saniye sürer, sonra program kendiliğinden açılır.";
        Error = null;
        CanRetry = CanSkip = false;
        Percent = 0;
        try
        {
            await ClientUpdater.UpdateAsync(Api, info.Version, new Progress<int>(p => Percent = p));
            Percent = null;
            Message = "Dosyalar hazır, program yeniden açılıyor...";
        }
        catch (Exception ex) when (ex is ApiException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = ex.Message;
            Percent = null;
            CanRetry = CanSkip = true;
        }
    }
}

/// <summary>
/// Ana PC güncelleniyor: tüm cihazlar bu ekranda bekler. Ana PC yeniden açılınca bağlantı ekranına dönülür;
/// sürüm değiştiyse program kendini de günceller.
/// </summary>
/// <param name="restoringFile">Doluysa güncelleme değil, yedekten geri yükleme (sürüm değişmez: Ana PC kapanıp açılınca devam edilir).</param>
public sealed partial class ServerUpdateWaitViewModel(ShellViewModel shell, string version, string? restoringFile = null) : ProgressPageViewModel(shell)
{
    private CancellationTokenSource? _cts;

    public override async Task OnShownAsync()
    {
        Heading = restoringFile is null ? "Sistem güncelleniyor" : "Yedekten geri yükleniyor";
        Message = restoringFile is not null
            ? $"Ana PC'deki veriler yedekten ({restoringFile}) geri yükleniyor. Bu birkaç dakika sürer; lütfen bilgisayarları kapatmayın. Bitince bu ekran kendiliğinden devam eder ve yeniden giriş yapılır."
            : $"Ana PC, Hancı {version} sürümüne güncelleniyor. Bu birkaç dakika sürer; lütfen bilgisayarları kapatmayın.\n"
                  + "Açık hesaplar korunur. Güncelleme bitince bu ekran kendiliğinden devam eder ve yeniden giriş yapılır.";
        Percent = null;
        await Session.Hub.StopAsync();
        Session.Api.SetToken(null);
        Session.User = null;
        Session.Menu = null;
        _cts = new CancellationTokenSource();
        _ = WaitAsync(_cts.Token);
    }

    public override void OnHidden() => _cts?.Cancel();

    private async Task WaitAsync(CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var sawDown = false;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(3), ct); }
            catch (TaskCanceledException) { return; }
            try
            {
                var info = await Api.GetAsync<ServerInfo>("/api/info");
                // Ana PC kapanıp açıldı (veya doğrudan yeni sürümle yanıt veriyor): devam
                if (sawDown || (restoringFile is null && info.Version == version))
                {
                    Message = "Ana PC hazır, bağlanılıyor...";
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
                    ShellViewModel.OnUi(() => _ = Shell.NavigateAsync(new ConnectViewModel(Shell)));
                    return;
                }
            }
            catch (ApiException) { sawDown = true; }
            catch (TaskCanceledException) { return; }

            if (DateTime.UtcNow - started > TimeSpan.FromMinutes(10))
                Error = (restoringFile is null ? "Güncelleme" : "Geri yükleme") + " beklenenden uzun sürüyor. Ana PC'nin açık olduğundan emin olun; bu ekran beklemeye devam ediyor.";
        }
    }
}

/// <summary>Yönetim: güncelleme durumu, şimdi / gün sonunda kur, dosyadan güncelle, güncelleme adresi.</summary>
public sealed partial class UpdateViewModel(ShellViewModel shell) : PageViewModel(shell)
{
    private CancellationTokenSource? _cts;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(StateText), nameof(IsWorking), nameof(IsReady), nameof(CanInstallNow),
        nameof(Available), nameof(ShowNotInstalledHint), nameof(ScheduledForDayEnd), nameof(CurrentVersion), nameof(AvailableInfo))]
    public partial UpdateStatusDto? Status { get; set; }

    [ObservableProperty] public partial string UpdateUrl { get; set; } = "";

    public string CurrentVersion => Status?.CurrentVersion ?? "";
    public string ClientVersion => ClientUpdater.CurrentVersion;
    public ReleaseInfoDto? Available => Status?.Available;
    public bool IsWorking => Status?.Phase is UpdatePhaseDto.Checking or UpdatePhaseDto.Downloading;
    public bool IsReady => Status is { Phase: UpdatePhaseDto.Ready, Available: not null };
    public bool CanInstallNow => IsReady && Status!.CanInstall;
    public bool ShowNotInstalledHint => Status is { CanInstall: false };
    public bool ScheduledForDayEnd => Status?.ScheduledForDayEnd == true;

    public string? AvailableInfo => Available is { } a
        ? $"Yayın tarihi {a.Date.ToLocalTime():dd.MM.yyyy}  ·  {a.Size / 1024.0 / 1024.0:N0} MB" : null;

    public string StateText => Status switch
    {
        null => "",
        { Phase: UpdatePhaseDto.Checking } => "Yeni sürüm kontrol ediliyor...",
        { Phase: UpdatePhaseDto.Downloading } s => $"Yeni sürüm indiriliyor... %{s.DownloadPercent}",
        { Phase: UpdatePhaseDto.Installing } => "Güncelleme kuruluyor...",
        { Phase: UpdatePhaseDto.Ready, Available: { } a } => $"Hancı {a.Version} indirildi, kurulmaya hazır.",
        { LastCheckAt: { } t } => $"Hancı güncel. Son kontrol: {t.ToLocalTime():dd.MM.yyyy HH:mm}",
        _ => "Henüz kontrol edilmedi.",
    };

    public override async Task OnShownAsync()
    {
        await LoadAsync();
        UpdateUrl = Status?.UpdateUrl ?? "";
        _cts = new CancellationTokenSource();
        _ = PollAsync(_cts.Token);
    }

    public override void OnHidden() => _cts?.Cancel();

    private async Task LoadAsync() => Status = await Api.GetAsync<UpdateStatusDto>("/api/admin/update");

    /// <summary>Kontrol/indirme sürerken ekranı canlı tut.</summary>
    private async Task PollAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(IsWorking ? 1 : 15), ct); }
            catch (TaskCanceledException) { return; }
            try { await LoadAsync(); }
            catch (ApiException) { }
        }
    }

    [RelayCommand]
    private Task CheckAsync() => Shell.RunAsync(async () =>
    {
        Status = await Api.PostAsync<UpdateStatusDto>("/api/admin/update/check");
        await Task.Delay(400);
        await LoadAsync();
    });

    [RelayCommand]
    private async Task InstallNowAsync()
    {
        if (Status is not { Available: { } a } s) return;
        var force = s.OpenChecks > 0;
        var question = force
            ? $"{s.OpenChecks} açık hesap var. Açık hesaplar korunur ama güncelleme sırasında (birkaç dakika) hiçbir cihazdan sipariş alınamaz.\n\nYine de şimdi güncellensin mi?"
            : $"Hancı {a.Version} kurulacak. Önce veritabanının yedeği alınır. Güncelleme birkaç dakika sürer; bu sırada tüm cihazlar bekleme ekranına geçer.\n\nBaşlasın mı?";
        if (!await Shell.ConfirmAsync("Şimdi Güncelle", question)) return;
        var ok = await Shell.RunAsync(async () => Status = await Api.PostAsync<UpdateStatusDto>("/api/admin/update/apply", new ApplyUpdateRequest(force)));
        if (ok) await Shell.NavigateAsync(new ServerUpdateWaitViewModel(Shell, a.Version));
    }

    [RelayCommand]
    private Task ToggleDayEndAsync() => Shell.RunAsync(async () =>
    {
        var on = !ScheduledForDayEnd;
        Status = await Api.PostAsync<UpdateStatusDto>("/api/admin/update/schedule", new ScheduleUpdateRequest(on));
        Shell.Toast(on ? "Gün sonu alınınca güncelleme otomatik kurulacak." : "Gün sonu güncellemesi iptal edildi.");
    });

    [RelayCommand]
    private Task SaveUrlAsync() => Shell.RunAsync(async () =>
    {
        await Api.PostAsync("/api/admin/settings", new SettingsDto(new Dictionary<string, string> { [SettingKeys.UpdateUrl] = UpdateUrl.Trim() }));
        Shell.Toast("Güncelleme adresi kaydedildi.");
        await CheckAsync();
    });

    /// <summary>İnternetsiz restoran: USB'deki surum.json seçilir; imzası ve kurulum dosyası aynı klasörden okunur.</summary>
    [RelayCommand]
    private async Task ImportAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Güncelleme dosyasını seçin (surum.json)",
            Filter = "Hancı güncellemesi (surum.json)|surum.json|Tüm JSON dosyaları|*.json",
        };
        if (dialog.ShowDialog() != true) return;

        var folder = Path.GetDirectoryName(dialog.FileName)!;
        var sigFile = dialog.FileName + UpdateFiles.SignatureSuffix;
        ReleaseManifest? manifest;
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(dialog.FileName);
            manifest = JsonSerializer.Deserialize<ReleaseManifest>(bytes, UpdateFiles.Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            await Shell.ShowMessageAsync("Dosyadan Güncelle", $"surum.json okunamadı: {ex.Message}");
            return;
        }
        var setup = manifest is null ? "" : Path.Combine(folder, Path.GetFileName(manifest.Setup));
        if (manifest is null || !File.Exists(sigFile) || !File.Exists(setup))
        {
            await Shell.ShowMessageAsync("Dosyadan Güncelle",
                $"Aynı klasörde şu üç dosya olmalı:\n• surum.json\n• surum.json.sig\n• {manifest?.Setup ?? "Hanci-Kurulum-x.y.z.exe"}");
            return;
        }
        if (!await Shell.ConfirmAsync("Dosyadan Güncelle", $"Hancı {manifest.Version} Ana PC'ye yüklenecek ve imzası doğrulanacak. Devam edilsin mi?")) return;

        await Shell.RunAsync(async () =>
        {
            await using var stream = File.OpenRead(setup);
            Status = await Api.UploadAsync<UpdateStatusDto>("/api/admin/update/import", stream, new Dictionary<string, string>
            {
                ["X-Hanci-Manifest"] = Convert.ToBase64String(bytes),
                ["X-Hanci-Signature"] = (await File.ReadAllTextAsync(sigFile, Encoding.ASCII)).Trim(),
            });
            Shell.Toast($"Hancı {manifest.Version} yüklendi ve doğrulandı. Şimdi veya gün sonunda kurabilirsiniz.");
        });
    }

    [RelayCommand] private Task BackAsync() => Shell.GoHomeAsync();
}
