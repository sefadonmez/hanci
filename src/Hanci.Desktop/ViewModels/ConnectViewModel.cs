using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hanci.Contracts;
using Hanci.Desktop.Services;

namespace Hanci.Desktop.ViewModels;

/// <summary>İlk açılış: Ana PC'yi bul, bu cihazı tanıt.</summary>
/// <remarks>Ana PC'nin sürümü bu programdan farklıysa önce program güncellenir (skipUpdate: kullanıcı "güncellemeden devam" dedi).</remarks>
public sealed partial class ConnectViewModel(ShellViewModel shell, bool autoConnect = true, bool skipUpdate = false) : PageViewModel(shell)
{
    public ObservableCollection<FoundServer> Servers { get; } = [];

    [ObservableProperty] public partial string ManualAddress { get; set; } = "";
    [ObservableProperty] public partial string TerminalName { get; set; } = shell.Session.Config.TerminalName;
    [ObservableProperty] public partial bool IsMainTerminal { get; set; } = shell.Session.Config.TerminalType == TerminalTypeDto.Main;
    /// <summary>Mutfak ekranı: giriş yapınca doğrudan mutfak ekranı açılır.</summary>
    [ObservableProperty] public partial bool IsKitchenTerminal { get; set; } = shell.Session.Config.TerminalType == TerminalTypeDto.KitchenDisplay;

    partial void OnIsMainTerminalChanged(bool value) { if (value) IsKitchenTerminal = false; }
    partial void OnIsKitchenTerminalChanged(bool value) { if (value) IsMainTerminal = false; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial bool IsSearching { get; set; }

    public override async Task OnShownAsync()
    {
        if (autoConnect && Session.Config.ServerUrl is { } url && await TryConnectAsync(url, silent: true)) return;
        await SearchAsync();
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        IsWaitingApproval = false;
        IsSearching = true;
        Status = "Ağda Ana PC aranıyor...";
        Servers.Clear();
        try
        {
            foreach (var s in await Discovery.FindAsync(TimeSpan.FromSeconds(2))) Servers.Add(s);
            Status = Servers.Count == 0
                ? "Ana PC bulunamadı. Ana PC'de Hancı sunucusunun çalıştığından emin olun veya IP adresini elle girin."
                : "Bağlanmak istediğiniz restoranı seçin.";
        }
        catch (System.Net.Sockets.SocketException ex)
        {
            Status = $"Ağ araması yapılamadı ({ex.Message}). IP adresini elle girin.";
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand] private Task ConnectFoundAsync(FoundServer server) => TryConnectAsync(server.Url, silent: false);

    [RelayCommand]
    private Task ConnectManualAsync()
    {
        var address = ManualAddress.Trim();
        if (address.Length == 0) { Status = "IP adresi girin (örn. 192.168.1.10)."; return Task.CompletedTask; }
        if (!address.StartsWith("http", StringComparison.OrdinalIgnoreCase)) address = "http://" + address;
        if (!address[(address.IndexOf("//", StringComparison.Ordinal) + 2)..].Contains(':')) address += ":" + ApiConstants.DefaultPort;
        return TryConnectAsync(address, silent: false);
    }

    private async Task<bool> TryConnectAsync(string url, bool silent)
    {
        IsWaitingApproval = false;
        Status = "Bağlanılıyor...";
        try
        {
            var config = Session.Config;
            config.TerminalName = string.IsNullOrWhiteSpace(TerminalName) ? Environment.MachineName : TerminalName.Trim();
            config.TerminalType = IsKitchenTerminal ? TerminalTypeDto.KitchenDisplay : IsMainTerminal ? TerminalTypeDto.Main : TerminalTypeDto.Waiter;

            Api.Configure(url, null);
            var info = await Api.GetAsync<ServerInfo>("/api/info");
            if (!skipUpdate && ClientUpdater.NeedsUpdate(info.Version))
            {
                if (ClientUpdater.CanSelfUpdate)
                {
                    config.ServerUrl = url; // program yeniden açılınca aynı Ana PC'ye bağlansın
                    config.Save();
                    await Shell.NavigateAsync(new ClientUpdateViewModel(Shell, info));
                    return true;
                }
                Shell.Toast($"Ana PC sürümü ({info.Version}) bu programın sürümünden ({ClientUpdater.CurrentVersion}) farklı.", isWarning: true, seconds: 8);
            }
            var terminal = await RegisterAsync(config);
            config.ServerUrl = url;
            config.Save();
            Api.Configure(url, terminal.Id, config.GetDeviceKey());
            Session.RestaurantName = info.RestaurantName;
            if (!terminal.Approved)
            {
                _ = WaitForApprovalAsync(terminal.Name);
                return true;
            }
            await Shell.NavigateAsync(new LoginViewModel(Shell));
            return true;
        }
        catch (ApiException ex)
        {
            Status = silent ? $"Kayıtlı Ana PC'ye ({url}) ulaşılamadı. {ex.Message}" : ex.Message;
            return false;
        }
    }

    /// <summary>Cihazı kaydettirir; ilk kayıtta sunucunun verdiği anahtar bu bilgisayarda şifreli saklanır.</summary>
    private async Task<TerminalInfo> RegisterAsync(LocalConfig config)
    {
        var terminal = await Api.PostAsync<TerminalInfo>("/api/terminals/register",
            new RegisterTerminalRequest(config.TerminalName, config.TerminalType, config.GetDeviceKey(), config.TerminalId));
        if (terminal.NewDeviceKey is { Length: > 0 } key) config.SetDeviceKey(key);
        config.TerminalId = terminal.Id;
        config.Save();
        return terminal;
    }

    [ObservableProperty] public partial bool IsWaitingApproval { get; set; }

    /// <summary>Yeni cihaz: yönetici Ana PC'de onaylayana kadar 5 sn'de bir sorar, onaylanınca giriş ekranına geçer.</summary>
    private async Task WaitForApprovalAsync(string name)
    {
        IsWaitingApproval = true;
        Status = $"Bu cihaz (\"{name}\") yönetici onayı bekliyor.\nAna PC'de Yönetim > Yazıcı ve Cihazlar'da bu cihazın satırındaki \"Onayla\" düğmesine basın. " +
                 "Onaylanınca bu ekran kendiliğinden devam eder.";
        while (IsWaitingApproval)
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            if (!IsWaitingApproval) return;
            try
            {
                if ((await RegisterAsync(Session.Config)).Approved)
                {
                    IsWaitingApproval = false;
                    await Shell.NavigateAsync(new LoginViewModel(Shell));
                    return;
                }
            }
            catch (ApiException ex)
            {
                IsWaitingApproval = false;
                Status = ex.Message;
            }
        }
    }
}
