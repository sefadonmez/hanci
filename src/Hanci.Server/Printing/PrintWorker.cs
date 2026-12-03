using System.Threading.Channels;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Printing;

/// <summary>Yeni fiş olduğunda yazdırma servisini uyandırır.</summary>
public sealed class PrintQueue
{
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    public void Signal() => _signal.Writer.TryWrite(true);
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await _signal.Reader.ReadAsync(cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
}

/// <summary>
/// Mutfak/bar fişlerini kuyruktan basar. Yazıcı çalışmazsa yedek yazıcıyı dener, olmazsa ekranlara uyarı gönderir
/// ve 10 dakika boyunca tekrar dener. 10 dakikadan eski fiş otomatik basılmaz (mutfağa bayat sipariş düşmesin);
/// yönetim ekranından elle yeniden basılabilir.
/// </summary>
public sealed class PrintWorker(IServiceScopeFactory scopes, PrintQueue queue, ILogger<PrintWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(15);
    private const int GiveUp = 999;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Yazdırma kuyruğu işlenemedi.");
            }
            await queue.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ProcessAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        var renderer = scope.ServiceProvider.GetRequiredService<ReceiptPrinter>();
        var transport = scope.ServiceProvider.GetRequiredService<PrinterTransport>();
        var notifier = scope.ServiceProvider.GetRequiredService<Notifier>();

        var now = DateTimeOffset.UtcNow;
        var windowStart = now - RetryWindow;
        var retryBefore = now - RetryEvery;

        var tickets = await db.KitchenTickets
            .Include(t => t.Lines)
            .Include(t => t.Station!).ThenInclude(s => s.Printer!).ThenInclude(p => p.FallbackPrinter)
            .Include(t => t.Check!).ThenInclude(c => c.Table!).ThenInclude(t => t.Area)
            .Include(t => t.CreatedBy)
            .AsSplitQuery()
            .Where(t => t.PrintStatus == PrintStatus.Queued
                        || (t.PrintStatus == PrintStatus.Failed && t.CreatedAt > windowStart && t.PrintedAt == null))
            .OrderBy(t => t.CreatedAt)
            .Take(50)
            .ToListAsync(ct);

        foreach (var ticket in tickets)
        {
            // Başarısız fiş yaklaşık 15 sn'de bir denenir: n. deneme, oluşturulmadan n*15 sn sonra.
            if (ticket.PrintStatus == PrintStatus.Failed
                && (ticket.PrintAttempts >= GiveUp || ticket.CreatedAt + RetryEvery * ticket.PrintAttempts > now)) continue;

            var station = ticket.Station!;
            var primary = station.Printer is { IsActive: true } p ? p : null;
            var fallback = primary?.FallbackPrinter is { IsActive: true } f ? f : null;

            if (primary is null && station.UsesKitchenDisplay)
            {
                // Sadece mutfak ekranı kullanılıyor: basılacak bir şey yok, fiş ekranda.
                ticket.PrintStatus = PrintStatus.Printed;
                ticket.LastError = null;
                await db.SaveChangesAsync(ct);
                continue;
            }

            if (primary is null)
            {
                ticket.PrintStatus = PrintStatus.Failed;
                ticket.PrintAttempts = GiveUp; // yazıcı yokken tekrar denemenin anlamı yok
                ticket.LastError = $"{station.Name} için yazıcı atanmamış.";
                await notifier.PrintFailedAsync($"{station.Name} için yazıcı atanmamış! Fiş basılamadı (Adisyon #{ticket.Check?.CheckNo}).");
                continue;
            }

            string? error = null;
            foreach (var printer in new[] { primary, fallback }.OfType<Printer>())
            {
                try
                {
                    var data = await renderer.RenderTicketAsync(ticket, printer, ct);
                    await transport.SendAsync(printer, data, ct);
                    ticket.PrintStatus = PrintStatus.Printed;
                    ticket.PrintedAt = DateTimeOffset.UtcNow;
                    if (printer != primary)
                        await notifier.PrintFailedAsync($"{primary.Name} çalışmıyor, fiş yedek yazıcıdan ({printer.Name}) basıldı.");
                    error = null;
                    break;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or PlatformNotSupportedException)
                {
                    error = $"{printer.Name}: {ex.Message}";
                    logger.LogWarning("Fiş basılamadı: {Error}", error);
                }
            }

            if (ticket.PrintStatus != PrintStatus.Printed)
            {
                ticket.PrintAttempts++;
                ticket.PrintStatus = PrintStatus.Failed;
                ticket.LastError = error;
                if (ticket.PrintAttempts == 1 || ticket.CreatedAt + RetryWindow <= now + RetryEvery)
                    await notifier.PrintFailedAsync($"{station.Name} fişi basılamadı (Adisyon #{ticket.Check?.CheckNo}): {error}");
            }
            await db.SaveChangesAsync(ct);
        }
    }
}
