using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Hanci.Contracts;

namespace Hanci.Server.Services;

/// <summary>
/// Garson bilgisayarları Ana PC'yi IP yazmadan bulsun diye yerel ağda UDP yayınına cevap verir.
/// İstemci "HANCI_DISCOVER_V1" yayınlar, sunucu ServerInfo (JSON) ile cevaplar.
/// </summary>
public sealed class DiscoveryWorker(SettingsService settings, IConfiguration config, ILogger<DiscoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        UdpClient udp;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, ApiConstants.DiscoveryPort));
        }
        catch (SocketException ex)
        {
            logger.LogWarning(ex, "Otomatik bulma portu ({Port}) açılamadı; garson PC'lerde IP elle girilmeli.", ApiConstants.DiscoveryPort);
            return;
        }

        using (udp)
        {
            var port = config.GetValue("Hanci:Port", ApiConstants.DefaultPort);
            var version = typeof(DiscoveryWorker).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var request = await udp.ReceiveAsync(stoppingToken);
                    if (Encoding.UTF8.GetString(request.Buffer) != ApiConstants.DiscoveryRequest) continue;
                    var info = new ServerInfo(await settings.GetAsync(SettingKeys.RestaurantName, stoppingToken), port, version);
                    await udp.SendAsync(JsonSerializer.SerializeToUtf8Bytes(info), request.RemoteEndPoint, stoppingToken);
                }
                catch (SocketException ex)
                {
                    logger.LogDebug(ex, "Bulma isteği işlenemedi.");
                }
            }
        }
    }
}
