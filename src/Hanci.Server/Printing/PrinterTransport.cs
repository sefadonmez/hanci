using System.Net.Sockets;
using System.Runtime.InteropServices;
using Hanci.Domain;
using Hanci.Domain.Entities;

namespace Hanci.Server.Printing;

/// <summary>Hazırlanan baytları yazıcıya ulaştırır: ağ (IP:9100) veya Windows yazıcısı (USB, paylaşımlı).</summary>
public sealed class PrinterTransport
{
    private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(4);

    public async Task SendAsync(Printer printer, byte[] data, CancellationToken ct)
    {
        switch (printer.Connection)
        {
            case PrinterConnection.Network:
                await SendNetworkAsync(printer.Address, printer.Port, data, ct);
                break;
            case PrinterConnection.WindowsDriver:
                await Task.Run(() => RawWindowsPrinter.Send(printer.Address, data), ct);
                break;
            default:
                throw new InvalidOperationException("Bilinmeyen yazıcı bağlantı tipi.");
        }
    }

    private static async Task SendNetworkAsync(string host, int port, byte[] data, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(NetworkTimeout);
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
            await using var stream = client.GetStream();
            await stream.WriteAsync(data, timeout.Token);
            await stream.FlushAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new IOException($"Yazıcı yanıt vermiyor ({host}:{port}). Açık ve ağa bağlı mı?");
        }
        catch (SocketException ex)
        {
            throw new IOException($"Yazıcıya bağlanılamadı ({host}:{port}): {ex.Message}");
        }
    }
}

/// <summary>Windows yazıcı sürücüsünü atlayıp ham ESC/POS gönderir (winspool "RAW" veri tipi).</summary>
internal static partial class RawWindowsPrinter
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        public string DocName;
        public string? OutputFile;
        public string DataType;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr handle);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDocPrinter(IntPtr handle, int level, ref DocInfo info);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr handle);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, byte[] data, int count, out int written);

    public static void Send(string printerName, byte[] data)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows yazıcısı sadece Windows'ta kullanılabilir.");
        if (!OpenPrinter(printerName, out var handle, IntPtr.Zero))
            throw new IOException($"Windows yazıcısı bulunamadı: \"{printerName}\" (hata {Marshal.GetLastWin32Error()}).");
        try
        {
            var info = new DocInfo { DocName = "Hanci", DataType = "RAW" };
            if (StartDocPrinter(handle, 1, ref info) == 0) throw new IOException($"Yazdırma başlatılamadı (hata {Marshal.GetLastWin32Error()}).");
            try
            {
                StartPagePrinter(handle);
                if (!WritePrinter(handle, data, data.Length, out var written) || written != data.Length)
                    throw new IOException($"Yazıcıya veri gönderilemedi (hata {Marshal.GetLastWin32Error()}).");
                EndPagePrinter(handle);
            }
            finally { EndDocPrinter(handle); }
        }
        finally { ClosePrinter(handle); }
    }
}
