using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Patron sayfasına kimler ulaşabilir. Sayfa ayrı bir portta (ana port + 2) çalışır ve o portta /patron dışında hiçbir şey yoktur.
/// Bağlantı ya bu bilgisayarın kendisinden ya da Tailscale ağından (100.64.0.0/10, fd7a:115c:a1e0::/48) gelmelidir;
/// restoranın yerel ağı (müşteri Wi-Fi'si dahil) ve internet kabul edilmez.
/// </summary>
public static class PatronAccess
{
    public static bool IsTailscale(IPAddress? a)
    {
        if (a is null) return false;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        var b = a.GetAddressBytes();
        if (a.AddressFamily == AddressFamily.InterNetwork) return b[0] == 100 && (b[1] & 0xC0) == 64;
        return a.AddressFamily == AddressFamily.InterNetworkV6 && b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0;
    }

    /// <summary>İstek hem Tailscale adresinden gelmeli hem de bu bilgisayarın Tailscale adresine ulaşmış olmalı (ya da ikisi de yerel).</summary>
    public static bool Accepts(IPAddress? remote, IPAddress? local) =>
        remote is not null && (IPAddress.IsLoopback(remote) || (IsTailscale(remote) && IsTailscale(local)));
}

public sealed record PatronOpenCheck(string Name, string Waiter, decimal Total, DateTimeOffset OpenedAt, int Guests);
public sealed record PatronModel(string RestaurantName, DateTimeOffset Now, DayReportDto? Day, bool DayOpen,
    IReadOnlyList<PatronOpenCheck> OpenChecks, IReadOnlyList<AmountLine> LastDays);

/// <summary>Patron sayfasının HTML'i: JavaScript yok, dışarıdan dosya yok (birim testlenir).</summary>
public static class PatronPage
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static string E(string? s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
    public static string Money(decimal p) => p.ToString("#,0.00", Tr) + " ₺";
    private static string Qty(decimal q) => q.ToString("0.##", Tr);
    private static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm", Tr);

    private static StringBuilder Head(string title, bool refresh)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"tr\">\n<head>\n<meta charset=\"utf-8\">\n")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n")
          .Append("<meta name=\"robots\" content=\"noindex\">\n");
        if (refresh) sb.Append("<meta http-equiv=\"refresh\" content=\"60\">\n");
        sb.Append("<title>").Append(E(title)).Append("</title>\n<style>\n").Append(Css).Append("</style>\n</head>\n<body>\n");
        return sb;
    }

    public static string Login(string restaurantName, string? error)
    {
        var sb = Head(restaurantName + " · Patron", false);
        sb.Append("<main class=\"login\">\n<h1>").Append(E(restaurantName)).Append("</h1>\n<p class=\"muted\">Patron özeti</p>\n");
        if (error is not null) sb.Append("<p class=\"error\">").Append(E(error)).Append("</p>\n");
        sb.Append("<form method=\"post\" action=\"/patron/giris\">\n")
          .Append("<input type=\"password\" name=\"sifre\" placeholder=\"Patron şifresi\" autocomplete=\"current-password\" required autofocus>\n")
          .Append("<button type=\"submit\">Giriş</button>\n</form>\n</main>\n</body>\n</html>\n");
        return sb.ToString();
    }

    public static string Build(PatronModel m)
    {
        var sb = Head(m.RestaurantName + " · Patron", true);
        sb.Append("<header><div><h1>").Append(E(m.RestaurantName)).Append("</h1><p>")
          .Append(m.Now.ToLocalTime().ToString("d MMMM dddd, HH:mm", Tr)).Append(" · her dakika yenilenir</p></div>")
          .Append("<form method=\"post\" action=\"/patron/cikis\"><button type=\"submit\" class=\"ghost\">Çıkış</button></form></header>\n<main>\n");

        var d = m.Day;
        if (d is null)
        {
            sb.Append("<p class=\"note\">Henüz iş günü açılmadı.</p>\n");
        }
        else
        {
            if (!m.DayOpen)
                sb.Append("<p class=\"note\">Gün kapandı (").Append(d.ClosedAt is { } c ? c.ToLocalTime().ToString("d MMMM HH:mm", Tr) : "")
                  .Append("). Aşağıdaki rakamlar o günün.</p>\n");

            var openTotal = m.OpenChecks.Sum(c => c.Total);
            sb.Append("<section class=\"cards\">\n");
            Card(sb, m.DayOpen ? "Bugünkü satış" : "Günün satışı", Money(d.NetSales), $"{d.CheckCount} hesap ödendi", "big");
            if (m.DayOpen) Card(sb, "Açık hesaplar", Money(openTotal), $"{m.OpenChecks.Count} hesap · {m.OpenChecks.Sum(c => c.Guests)} kişi", "");
            Card(sb, "Ortalama hesap", Money(d.AverageCheck), $"{d.GuestCount} kişi", "");
            sb.Append("</section>\n");

            Table(sb, "Ödemeler", d.PaymentsByMethod.Select(p => (p.Name, $"{Qty(p.Quantity)} adet", Money(p.Amount))));

            // Dikkat edilmesi gerekenler: iptal, ikram, indirim, kasadan çıkış, kasa farkı
            var outs = (d.CashMovements ?? []).Where(x => x.Type == CashMovementTypeDto.Out).ToList();
            var watch = new List<(string, string, string)>();
            if (d.CancelledCount > 0) watch.Add(("İptal", $"{d.CancelledCount} ürün", Money(d.CancelledTotal)));
            if (d.ComplimentaryCount > 0) watch.Add(("İkram", $"{d.ComplimentaryCount} ürün", Money(d.ComplimentaryTotal)));
            if (d.DiscountTotal > 0) watch.Add(("İndirim", "", Money(d.DiscountTotal)));
            if (outs.Count > 0) watch.Add(("Kasadan çıkış", $"{outs.Count} kayıt", Money(outs.Sum(x => x.Amount))));
            foreach (var s in d.CashSessions.Where(s => s.Difference is { } diff && diff != 0))
                watch.Add(($"Kasa farkı ({s.UserName})", s.Difference > 0 ? "fazla" : "eksik", Money(s.Difference!.Value)));
            Table(sb, "Dikkat", watch, "Bugün iptal, ikram, indirim ya da kasadan çıkış yok.");

            if (outs.Count > 0)
                Table(sb, "Kasadan çıkışlar", outs.Select(x => ($"{Time(x.CreatedAt)} {x.Reason}", x.UserName, Money(x.Amount))));

            if (m.DayOpen)
                Table(sb, "Açık hesaplar", m.OpenChecks.OrderBy(c => c.OpenedAt)
                    .Select(c => (c.Name, $"{c.Waiter} · {Time(c.OpenedAt)}", Money(c.Total))), "Açık hesap yok.");

            Table(sb, "En çok satanlar", d.TopProducts.Take(10).Select(p => (p.Name, $"{Qty(p.Quantity)} adet", Money(p.Amount))));
            Table(sb, "Garsonlar", d.SalesByWaiter.Select(w => (w.Name, $"{Qty(w.Quantity)} hesap", Money(w.Amount))));
        }

        if (m.LastDays.Count > 0)
        {
            var max = Math.Max(1, m.LastDays.Max(x => x.Amount));
            sb.Append("<section><h2>Son 7 gün</h2>\n<ul class=\"bars\">");
            foreach (var x in m.LastDays)
                sb.Append("<li><span class=\"lbl\">").Append(E(x.Name)).Append("</span><span class=\"bar\"><i style=\"width:")
                  .Append(Math.Round(x.Amount / max * 100, 1).ToString(CultureInfo.InvariantCulture)).Append("%\"></i></span><span class=\"amt\">")
                  .Append(Money(x.Amount)).Append("</span></li>");
            sb.Append("</ul>\n</section>\n");
        }

        sb.Append("</main>\n<footer>Hancı · sadece görüntüleme. Bu sayfadan hiçbir şey değiştirilemez.</footer>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static void Card(StringBuilder sb, string title, string value, string sub, string cls) =>
        sb.Append("<div class=\"card ").Append(cls).Append("\"><span>").Append(E(title)).Append("</span><b>").Append(E(value))
          .Append("</b><small>").Append(E(sub)).Append("</small></div>\n");

    private static void Table(StringBuilder sb, string title, IEnumerable<(string Name, string Detail, string Amount)> rows, string? empty = null)
    {
        var list = rows.ToList();
        if (list.Count == 0 && empty is null) return;
        sb.Append("<section><h2>").Append(E(title)).Append("</h2>\n");
        if (list.Count == 0) sb.Append("<p class=\"muted\">").Append(E(empty)).Append("</p>\n");
        else
        {
            sb.Append("<ul class=\"rows\">");
            foreach (var (name, detail, amount) in list)
                sb.Append("<li><span class=\"n\">").Append(E(name)).Append("<small>").Append(E(detail)).Append("</small></span><span class=\"a\">")
                  .Append(E(amount)).Append("</span></li>");
            sb.Append("</ul>\n");
        }
        sb.Append("</section>\n");
    }

    private const string Css = """
        :root{--p:#0F766E;--a:#D97706;--bg:#FAF7F2;--t:#1F2937;--m:#6B7280;--line:#E7E1D8}
        *{box-sizing:border-box}
        body{margin:0;font-family:system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;background:var(--bg);color:var(--t);line-height:1.4}
        header{display:flex;justify-content:space-between;align-items:center;gap:12px;background:var(--p);color:#fff;padding:12px 16px}
        header h1{margin:0;font-size:1.25rem}header p{margin:2px 0 0;font-size:.85rem;opacity:.85}
        main{max-width:760px;margin:0 auto;padding:12px}
        section{background:#fff;border:1px solid var(--line);border-radius:12px;padding:12px 14px;margin:0 0 12px}
        h2{margin:0 0 8px;font-size:1rem;color:var(--p)}
        .cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:10px;background:none;border:0;padding:0}
        .card{background:#fff;border:1px solid var(--line);border-radius:12px;padding:12px 14px;display:flex;flex-direction:column}
        .card span{font-size:.85rem;color:var(--m)}.card b{font-size:1.35rem;white-space:nowrap}.card small{color:var(--m)}
        .card.big{grid-column:1/-1;background:var(--p);color:#fff;border-color:var(--p)}.card.big span,.card.big small{color:#fff;opacity:.85}.card.big b{font-size:1.7rem}
        .rows{list-style:none;margin:0;padding:0}
        .rows li{display:flex;justify-content:space-between;align-items:center;gap:12px;padding:7px 0;border-top:1px solid var(--line)}
        .rows li:first-child{border-top:0}
        .n small{display:block;color:var(--m);font-size:.8rem}.a{font-weight:600;white-space:nowrap}
        .bars{list-style:none;margin:0;padding:0}
        .bars li{display:grid;grid-template-columns:5.5em 1fr auto;align-items:center;gap:8px;padding:4px 0;font-size:.9rem}
        .bar{background:#F1ECE4;border-radius:4px;height:12px;overflow:hidden}.bar i{display:block;height:100%;background:var(--a)}
        .amt{white-space:nowrap;font-weight:600}
        .note{background:#FEF3C7;border:1px solid #FCD34D;border-radius:10px;padding:10px 12px}
        .muted{color:var(--m)}.error{color:#B91C1C;font-weight:600}
        button{font:inherit;border:0;border-radius:10px;padding:10px 16px;background:var(--p);color:#fff;font-weight:600}
        button.ghost{background:rgba(255,255,255,.15);padding:8px 12px}
        .login{max-width:360px;margin:12vh auto;text-align:center}
        .login h1{color:var(--p);margin-bottom:0}
        .login form{display:flex;flex-direction:column;gap:10px;margin-top:20px}
        input{font:inherit;padding:12px;border:1px solid var(--line);border-radius:10px;background:#fff}
        footer{text-align:center;color:var(--m);font-size:.8rem;padding:8px 16px 24px}
        """;
}

/// <summary>
/// Patron sayfası: açma/kapama, şifre, oturumlar, giriş kilidi ve güvenlik duvarı kuralı.
/// Kapalıyken güvenlik duvarında kapı yoktur; açılınca yalnızca Tailscale adreslerine (100.64.0.0/10) izin veren kural eklenir.
/// </summary>
public sealed class PatronService(IServiceScopeFactory scopes, SettingsService settings, IConfiguration config, ILogger<PatronService> logger)
{
    // settings tablosunda; SettingsService.Defaults'ta OLMADIKLARI için genel ayar ekranından okunamaz/yazılamaz
    private const string KEnabled = "Patron.Enabled", KHash = "Patron.PasswordHash";
    public const string CookieName = "hanci_patron";
    public const string FirewallRule = "Hanci Patron (yalnizca Tailscale)";
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, DateTimeOffset> _sessions = new();
    private readonly Lock _gate = new();
    private int _failures;
    private DateTimeOffset _lockedUntil;
    private volatile bool _enabled;
    private volatile string? _hash;
    private volatile string? _firewallError;

    public int Port { get; } = PortFor(config);
    public static int PortFor(IConfiguration config) => config.GetValue("Hanci:Port", ApiConstants.DefaultPort) + 2;
    public bool Enabled => _enabled;

    /// <summary>Sunucu açılırken: ayarları okur, güvenlik duvarını ayarla eşitler.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        var v = await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("Patron.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        _hash = v.GetValueOrDefault(KHash) is { Length: > 0 } h ? h : null;
        _enabled = v.GetValueOrDefault(KEnabled) == "1" && _hash is not null;
        SyncFirewall();
    }

    public PatronSettingsDto GetSettings()
    {
        var ts = TailscaleCli.Read();
        return new(_enabled, _hash is not null, Port, TailscaleAddresses(), ts.Name, _firewallError, IsLocked, ts.Funnel);
    }

    public async Task SaveSettingsAsync(SavePatronRequest r, CancellationToken ct)
    {
        string? newHash = null;
        if (r.Password is { Length: > 0 } pw)
        {
            if (pw.Length < 8) throw new BusinessException("Patron şifresi en az 8 karakter olmalı.");
            if (pw.Length > 128) throw new BusinessException("Patron şifresi en fazla 128 karakter olabilir.");
            if (pw.All(char.IsDigit)) throw new BusinessException("Patron şifresi sadece rakamdan oluşmasın; harf de ekleyin.");
            newHash = SecretHasher.Hash(pw);
        }
        if (r.Enabled && newHash is null && _hash is null) throw new BusinessException("Patron sayfasını açmak için önce bir şifre belirleyin.");

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        var values = new Dictionary<string, string> { [KEnabled] = r.Enabled ? "1" : "0" };
        if (newHash is not null) values[KHash] = newHash;
        foreach (var (key, value) in values)
        {
            var row = await db.Settings.FindAsync([key], ct);
            if (row is null) db.Settings.Add(new Setting { Key = key, Value = value });
            else row.Value = value;
        }
        scope.ServiceProvider.GetRequiredService<AuditService>().Log("Patron.Saved", "Setting", null,
            new { r.Enabled, Password = newHash is null ? "değişmedi" : "yenilendi" });
        await db.SaveChangesAsync(ct);

        if (newHash is not null) _hash = newHash;
        _enabled = r.Enabled;
        // Şifre değiştiyse ya da sayfa kapandıysa açık oturumlar kapanır
        if (newHash is not null || !r.Enabled) _sessions.Clear();
        SyncFirewall();
    }

    // ---------- Giriş ----------

    public bool IsLocked { get { lock (_gate) return _lockedUntil > DateTimeOffset.UtcNow; } }

    /// <summary>Şifre doğruysa yeni oturum anahtarı döner. Kilit tüm cihazlar için ortaktır: 5 hatalı denemede 15 dakika.</summary>
    public async Task<(string? Session, string? Error)> LoginAsync(string? password, string remote, CancellationToken ct)
    {
        if (IsLocked) return (null, "Çok fazla hatalı deneme. 15 dakika sonra tekrar deneyin.");
        var hash = _hash;
        var ok = hash is not null && !string.IsNullOrEmpty(password) && password.Length <= 128 && SecretHasher.Verify(password, hash);

        // Önce sayaç: kayıt yazılamasa bile hatalı deneme sayılır
        lock (_gate)
        {
            if (ok) _failures = 0;
            else if (++_failures >= MaxFailures) { _failures = 0; _lockedUntil = DateTimeOffset.UtcNow.Add(LockDuration); }
        }
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
            db.AuditLogs.Add(new AuditLog { Action = ok ? "Patron.Login" : "Patron.LoginFailed", EntityType = "Patron",
                DetailsJson = System.Text.Json.JsonSerializer.Serialize(new { Device = remote }) });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Patron girişi kaydedilemedi"); }

        if (!ok)
        {
            logger.LogWarning("Patron sayfasına hatalı giriş denemesi: {Remote}", remote);
            return (null, "Şifre hatalı.");
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var (k, exp) in _sessions) if (exp <= now) _sessions.TryRemove(k, out _);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        _sessions[token] = now.Add(SessionLifetime);
        return (token, null);
    }

    public bool IsValidSession(string? token) =>
        !string.IsNullOrEmpty(token) && _sessions.TryGetValue(token, out var exp) && exp > DateTimeOffset.UtcNow;

    public void Logout(string? token) { if (token is not null) _sessions.TryRemove(token, out _); }

    // ---------- Sayfa ----------

    public async Task<string> RestaurantNameAsync(CancellationToken ct) => await settings.GetAsync(SettingKeys.RestaurantName, ct);

    public async Task<PatronModel> BuildModelAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();

        var day = await db.BusinessDays.AsNoTracking().Where(d => d.Status == BusinessDayStatus.Open).FirstOrDefaultAsync(ct)
                  ?? await db.BusinessDays.AsNoTracking().OrderByDescending(d => d.OpenedAt).FirstOrDefaultAsync(ct);
        var open = day?.Status == BusinessDayStatus.Open;

        var openChecks = new List<PatronOpenCheck>();
        if (day is not null && open)
        {
            var rows = await db.Checks.AsNoTracking().Where(c => c.BusinessDayId == day.Id && c.Status == CheckStatus.Open)
                .Select(c => new { c.CheckNo, c.OrderType, Table = c.Table!.Name, Waiter = c.Waiter!.FullName, c.Total, c.OpenedAt, c.GuestCount })
                .ToListAsync(ct);
            openChecks = rows.Select(c => new PatronOpenCheck(
                c.OrderType switch { OrderType.DineIn => c.Table is null ? $"#{c.CheckNo}" : c.Table.All(char.IsDigit) ? $"Masa {c.Table}" : c.Table, OrderType.TakeAway => $"Gel-al #{c.CheckNo}", _ => $"Paket #{c.CheckNo}" },
                c.Waiter, c.Total, c.OpenedAt, c.GuestCount)).ToList();
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        var range = await reports.RangeReportAsync(today.AddDays(-6), today, ct);
        var byDay = range.SalesByDay.ToDictionary(x => x.Name, x => x.Amount);
        var last = Enumerable.Range(0, 7).Select(i => today.AddDays(i - 6))
            .Select(dt => new AmountLine(dt.ToString("ddd d", CultureInfo.GetCultureInfo("tr-TR")), 0, byDay.GetValueOrDefault(dt.ToString("dd.MM.yyyy"))))
            .ToList();

        return new PatronModel(await settings.GetAsync(SettingKeys.RestaurantName, ct), DateTimeOffset.Now,
            day is null ? null : await reports.DayReportAsync(day.Id, ct), open, openChecks, last);
    }

    // ---------- Ağ ----------

    public static List<string> TailscaleAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address))
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork && PatronAccess.IsTailscale(a))
                .Select(a => a.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return []; }
    }

    /// <summary>
    /// Güvenlik duvarı kuralı yalnızca kurulu sunucuda (Windows servisi) yönetilir; geliştirmede bilgisayarın ayarına dokunulmaz.
    /// Kural: bu port, yalnızca Tailscale adreslerinden, yalnızca Hancı sunucusu için.
    /// </summary>
    private void SyncFirewall()
    {
        if (!Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()) return;
        try
        {
            Netsh(["advfirewall", "firewall", "delete", "rule", $"name={FirewallRule}"], allowFail: true);
            if (_enabled)
                Netsh(["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}", "dir=in", "action=allow", "protocol=TCP",
                    $"localport={Port}", "remoteip=100.64.0.0/10", "profile=any", $"program={Environment.ProcessPath}"], allowFail: false);
            _firewallError = null;
        }
        catch (Exception ex)
        {
            _firewallError = "Güvenlik duvarı kuralı eklenemedi: " + ex.Message;
            logger.LogError(ex, "Patron sayfası güvenlik duvarı kuralı");
        }
    }

    private static void Netsh(string[] args, bool allowFail)
    {
        var psi = new ProcessStartInfo("netsh.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
        p.WaitForExit(30_000);
        if (!allowFail && p.ExitCode != 0) throw new InvalidOperationException($"netsh çıkış kodu {p.ExitCode}");
    }
}
