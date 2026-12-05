using System.Runtime.InteropServices;
using System.Windows;

namespace Hanci.Desktop.Services;

/// <summary>Bilgisayara bağlı ekran (monitör). Bounds fiziksel piksel cinsindendir.</summary>
public sealed record MonitorInfo(string DeviceName, Rect Bounds, bool IsPrimary)
{
    public string Text => $"{(IsPrimary ? "Ana ekran" : "Ekran")} {DeviceName.Replace(@"\\.\DISPLAY", "")} ({Bounds.Width:0}×{Bounds.Height:0})";
}

/// <summary>Windows'tan ekran listesini alır (WPF'te çoklu ekran bilgisi yok).</summary>
public static class Monitors
{
    public static IReadOnlyList<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (h, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref info))
            {
                var r = info.rcMonitor;
                list.Add(new MonitorInfo(info.szDevice, new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (info.dwFlags & 1) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.DeviceName).ToList();
    }

    /// <summary>Seçilen ekran; yoksa ana ekran dışındaki ilk ekran; o da yoksa null (tek ekran).</summary>
    public static MonitorInfo? Find(string? deviceName)
    {
        var all = All();
        return all.FirstOrDefault(m => m.DeviceName == deviceName && !m.IsPrimary) ?? all.FirstOrDefault(m => !m.IsPrimary);
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
}
