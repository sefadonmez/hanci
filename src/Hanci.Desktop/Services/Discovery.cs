using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Hanci.Contracts;

namespace Hanci.Desktop.Services;

public sealed record FoundServer(string Url, string RestaurantName, string Version);

/// <summary>Yerel ağa yayın yapıp Hancı sunucularını bulur (Ana PC'nin IP'sini bilmeye gerek kalmaz).</summary>
public static class Discovery
{
    public static async Task<List<FoundServer>> FindAsync(TimeSpan wait)
    {
        var found = new Dictionary<string, FoundServer>();
        // Bu bilgisayarın kendi IP'lerinden gelen cevap "localhost" ile aynı sunucudur: tek satır göster.
        var ownAddresses = new HashSet<IPAddress>([IPAddress.Loopback, IPAddress.IPv6Loopback]);
        try { foreach (var a in await Dns.GetHostAddressesAsync(Dns.GetHostName())) ownAddresses.Add(a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a); }
        catch (System.Net.Sockets.SocketException) { /* ad çözülemedi: sadece loopback */ }
        using var udp = new UdpClient(0) { EnableBroadcast = true };
        var payload = Encoding.UTF8.GetBytes(ApiConstants.DiscoveryRequest);
        await udp.SendAsync(payload, new IPEndPoint(IPAddress.Broadcast, ApiConstants.DiscoveryPort));
        await udp.SendAsync(payload, new IPEndPoint(IPAddress.Loopback, ApiConstants.DiscoveryPort)); // aynı bilgisayar

        using var cts = new CancellationTokenSource(wait);
        try
        {
            while (true)
            {
                var result = await udp.ReceiveAsync(cts.Token);
                try
                {
                    var info = JsonSerializer.Deserialize<ServerInfo>(result.Buffer);
                    if (info is null) continue;
                    var address = result.RemoteEndPoint.Address;
                    if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
                    var host = ownAddresses.Contains(address) ? "localhost" : address.ToString();
                    var url = $"http://{host}:{info.Port}";
                    found.TryAdd(url, new FoundServer(url, info.RestaurantName, info.Version));
                }
                catch (JsonException) { /* başka bir yazılımın cevabı */ }
            }
        }
        catch (OperationCanceledException) { }
        return [.. found.Values];
    }
}
