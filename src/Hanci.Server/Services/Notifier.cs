using Hanci.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Hanci.Server.Services;

/// <summary>Tüm ekranların dinlediği anlık bildirim kanalı. İstemciler sadece dinler, komutlar API'den gider.</summary>
[Authorize]
public sealed class PosHub : Hub;

public sealed class Notifier(IHubContext<PosHub> hub, QrMenuService qrMenu, ILogger<Notifier> logger)
{
    private async Task Send(string method, params object[] args)
    {
        try
        {
            await hub.Clients.All.SendCoreAsync(method, args);
        }
        catch (Exception ex)
        {
            // Bildirim gidemese de işlem kaydedilmiştir; ekranlar bir sonraki yenilemede görür.
            logger.LogWarning(ex, "Bildirim gönderilemedi: {Method}", method);
        }
    }

    public async Task CheckChangedAsync(Guid checkId, bool tablesChanged)
    {
        await Send(HubEvents.CheckChanged, checkId);
        if (tablesChanged) await Send(HubEvents.TablesChanged);
    }

    public Task TablesChangedAsync() => Send(HubEvents.TablesChanged);
    public Task MenuChangedAsync()
    {
        qrMenu.MenuChanged(); // QR menü (açıksa) 1 dakika sonra yeniden yayınlanır
        return Send(HubEvents.MenuChanged);
    }
    public Task DayChangedAsync() => Send(HubEvents.DayChanged);
    public Task PrintFailedAsync(string message) => Send(HubEvents.PrintFailed, message);
    public Task ServerUpdatingAsync(string version) => Send(HubEvents.ServerUpdating, version);
    public Task ServerRestoringAsync(string fileName) => Send(HubEvents.ServerRestoring, fileName);
    public Task KitchenChangedAsync() => Send(HubEvents.KitchenChanged);
    public Task OrderReadyAsync(OrderReadyDto ready) => Send(HubEvents.OrderReady, ready);
    public Task IncomingCallAsync(IncomingCallDto call) => Send(HubEvents.IncomingCall, call);
    public Task ReservationsChangedAsync() => Send(HubEvents.ReservationsChanged);
    public Task StockChangedAsync() => Send(HubEvents.StockChanged);
}
