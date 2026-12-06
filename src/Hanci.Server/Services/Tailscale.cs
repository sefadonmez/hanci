using System.Diagnostics;
using System.Text.Json;

namespace Hanci.Server.Services;

/// <param name="Name">MagicDNS kısa adı (örn. "ana-pc"); MagicDNS kapalıysa null.</param>
/// <param name="FullName">Tam ad (örn. "ana-pc.tailxxxx.ts.net").</param>
/// <param name="Funnel">Tailscale Funnel açık: bilgisayarın bir kısmı internete açılmış.</param>
/// <param name="Serve">Tailscale Serve açık: bir port Tailscale ağına paylaşılmış.</param>
public sealed record TailscaleState(bool Installed, bool Running, string? Name, string? FullName, bool Serve, bool Funnel);

/// <summary>
/// Tailscale'in durumunu kendi komut satırı aracından OKUR (status, serve status). Hiçbir Tailscale ayarını değiştirmez.
/// Sonuç 30 saniye önbellekte tutulur.
/// </summary>
public static class TailscaleCli
{
    private static readonly Lock Gate = new();
    private static (DateTime At, TailscaleState State)? _cache;

    public static string ExePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");

    public static TailscaleState Read()
    {
        lock (Gate)
        {
            if (_cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(30)) return c.State;
        }
        var state = ReadNow();
        lock (Gate) _cache = (DateTime.UtcNow, state);
        return state;
    }

    private static TailscaleState ReadNow()
    {
        if (!File.Exists(ExePath)) return new(false, false, null, null, false, false);
        try
        {
            string? name = null, full = null;
            var running = false;
            if (Run("status", "--json") is { } status)
            {
                using var doc = JsonDocument.Parse(status);
                var root = doc.RootElement;
                running = root.TryGetProperty("BackendState", out var b) && b.GetString() == "Running";
                var magic = root.TryGetProperty("CurrentTailnet", out var t) && t.ValueKind == JsonValueKind.Object
                            && t.TryGetProperty("MagicDNSEnabled", out var m) && m.ValueKind == JsonValueKind.True;
                if (magic && root.TryGetProperty("Self", out var self) && self.TryGetProperty("DNSName", out var dns) && dns.GetString() is { Length: > 0 } d)
                {
                    full = d.TrimEnd('.');
                    name = full.Split('.')[0];
                }
            }
            var (serve, funnel) = ParseServe(Run("serve", "status", "--json"));
            return new(true, running, name, full, serve, funnel);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new(true, false, null, null, false, false);
        }
    }

    /// <summary>"serve status --json": boş nesne = kapalı; AllowFunnel içinde true varsa Funnel açık.</summary>
    public static (bool Serve, bool Funnel) ParseServe(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return (false, false);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (false, false);
            var serve = root.EnumerateObject().Any(p => p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array
                ? p.Value.ValueKind == JsonValueKind.Object ? p.Value.EnumerateObject().Any() : p.Value.GetArrayLength() > 0
                : p.Value.ValueKind != JsonValueKind.Null);
            var funnel = root.TryGetProperty("AllowFunnel", out var f) && f.ValueKind == JsonValueKind.Object
                         && f.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.True);
            return (serve || funnel, funnel);
        }
        catch (JsonException) { return (false, false); }
    }

    private static string? Run(params string[] args)
    {
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        if (p is null) return null;
        var errTask = p.StandardError.ReadToEndAsync();
        var outTask = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(5000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
        _ = errTask.Result;
        return p.ExitCode == 0 ? outTask.Result : null;
    }
}
