using Hanci.Contracts;
using Microsoft.AspNetCore.SignalR.Client;

namespace Hanci.Desktop.Services;

/// <summary>Sunucudan gelen anlık bildirimler. Bağlantı koparsa kendini yeniden bağlar.</summary>
public sealed class HubClient
{
    private HubConnection? _connection;

    public event Action? TablesChanged;
    public event Action<Guid>? CheckChanged;
    public event Action? MenuChanged;
    public event Action? DayChanged;
    public event Action<string>? PrintFailed;
    /// <summary>Ana PC güncellemeye başladı (yeni sürüm numarası).</summary>
    public event Action<string>? ServerUpdating;
    /// <summary>Ana PC yedekten geri yükleniyor (yedek dosyasının adı).</summary>
    public event Action<string>? ServerRestoring;
    public event Action<bool>? ConnectionChanged;
    /// <summary>Telefon çalıyor (Caller ID).</summary>
    public event Action<IncomingCallDto>? IncomingCall;
    /// <summary>Mutfak ekranı fişleri değişti.</summary>
    public event Action? KitchenChanged;
    /// <summary>Mutfak "hazır" dedi.</summary>
    public event Action<OrderReadyDto>? OrderReady;
    public event Action? ReservationsChanged;
    public event Action? StockChanged;

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;

    public async Task StartAsync(string baseUrl, string token)
    {
        await StopAsync();
        var connection = _connection = new HubConnectionBuilder()
            .WithUrl(baseUrl + ApiConstants.HubPath, o => o.AccessTokenProvider = () => Task.FromResult<string?>(token))
            .WithAutomaticReconnect([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)])
            .Build();

        _connection.On(HubEvents.TablesChanged, () => TablesChanged?.Invoke());
        _connection.On<Guid>(HubEvents.CheckChanged, id => CheckChanged?.Invoke(id));
        _connection.On(HubEvents.MenuChanged, () => MenuChanged?.Invoke());
        _connection.On(HubEvents.DayChanged, () => DayChanged?.Invoke());
        _connection.On<string>(HubEvents.PrintFailed, m => PrintFailed?.Invoke(m));
        _connection.On<string>(HubEvents.ServerUpdating, v => ServerUpdating?.Invoke(v));
        _connection.On<string>(HubEvents.ServerRestoring, f => ServerRestoring?.Invoke(f));
        _connection.On<IncomingCallDto>(HubEvents.IncomingCall, c => IncomingCall?.Invoke(c));
        _connection.On(HubEvents.KitchenChanged, () => KitchenChanged?.Invoke());
        _connection.On<OrderReadyDto>(HubEvents.OrderReady, r => OrderReady?.Invoke(r));
        _connection.On(HubEvents.ReservationsChanged, () => ReservationsChanged?.Invoke());
        _connection.On(HubEvents.StockChanged, () => StockChanged?.Invoke());
        _connection.Reconnecting += _ => { ConnectionChanged?.Invoke(false); return Task.CompletedTask; };
        _connection.Reconnected += _ =>
        {
            ConnectionChanged?.Invoke(true);
            TablesChanged?.Invoke(); // kopukken kaçırılanlar için yenile
            KitchenChanged?.Invoke();
            return Task.CompletedTask;
        };
        _connection.Closed += async _ =>
        {
            // Çıkış yapıldıysa (StopAsync) bu bağlantı artık geçerli değil: uyarı da yeniden deneme de yok.
            if (!ReferenceEquals(_connection, connection)) return;
            ConnectionChanged?.Invoke(false);
            // Otomatik yeniden bağlanma da pes ettiyse 15 sn'de bir dene
            while (ReferenceEquals(_connection, connection) && connection.State == HubConnectionState.Disconnected)
            {
                await Task.Delay(TimeSpan.FromSeconds(15));
                if (!ReferenceEquals(_connection, connection)) return;
                try { await connection.StartAsync(); ConnectionChanged?.Invoke(true); TablesChanged?.Invoke(); }
                catch (Exception) { /* tekrar denenecek */ }
            }
        };

        await _connection.StartAsync();
        ConnectionChanged?.Invoke(true);
    }

    public async Task StopAsync()
    {
        if (_connection is { } c)
        {
            _connection = null;
            await c.DisposeAsync();
        }
    }
}
