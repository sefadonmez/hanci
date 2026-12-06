using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>Gün sonu mesajının metni (veritabanından bağımsız; birim testlenir). Düz metin: Telegram biçimlendirmesi kullanılmaz.</summary>
public static class TelegramReport
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static string M(decimal v) => v.ToString("#,0.00", Tr) + " ₺";

    public static string DayEnd(string restaurant, DayReportDto d)
    {
        var sb = new StringBuilder();
        sb.Append("🧾 ").Append(restaurant).Append(" · Gün sonu\n")
          .Append(d.Date.ToString("d MMMM yyyy dddd", Tr));
        if (d.ClosedAt is { } c) sb.Append(" (kapanış ").Append(c.ToLocalTime().ToString("HH:mm", Tr)).Append(')');
        sb.Append("\n\n")
          .Append("Satış: ").Append(M(d.NetSales)).Append('\n')
          .Append("Hesap: ").Append(d.CheckCount).Append(" · Kişi: ").Append(d.GuestCount).Append(" · Ortalama: ").Append(M(d.AverageCheck)).Append('\n');

        if (d.PaymentsByMethod.Count > 0)
        {
            sb.Append("\nÖdemeler\n");
            foreach (var p in d.PaymentsByMethod) sb.Append("• ").Append(p.Name).Append(": ").Append(M(p.Amount)).Append('\n');
        }

        var outs = (d.CashMovements ?? []).Where(x => x.Type == CashMovementTypeDto.Out).ToList();
        var watch = new List<string>();
        if (d.CancelledCount > 0) watch.Add($"İptal: {d.CancelledCount} ürün, {M(d.CancelledTotal)}");
        if (d.ComplimentaryCount > 0) watch.Add($"İkram: {d.ComplimentaryCount} ürün, {M(d.ComplimentaryTotal)}");
        if (d.DiscountTotal > 0) watch.Add($"İndirim: {M(d.DiscountTotal)}");
        if (outs.Count > 0) watch.Add($"Kasadan çıkış: {outs.Count} kayıt, {M(outs.Sum(x => x.Amount))}");
        foreach (var s in d.CashSessions.Where(s => s.Difference is { } diff && diff != 0))
            watch.Add($"Kasa farkı ({s.UserName}): {(s.Difference > 0 ? "+" : "")}{M(s.Difference!.Value)}");
        if (watch.Count > 0)
        {
            sb.Append("\n⚠️ Dikkat\n");
            foreach (var w in watch) sb.Append("• ").Append(w).Append('\n');
        }

        if (d.TopProducts.Count > 0)
        {
            sb.Append("\nEn çok satanlar\n");
            foreach (var p in d.TopProducts.Take(5)) sb.Append("• ").Append(p.Name).Append(" × ").Append(p.Quantity.ToString("0.##", Tr)).Append(": ").Append(M(p.Amount)).Append('\n');
        }
        sb.Append("\nHancı");
        return sb.ToString();
    }
}

/// <summary>
/// Telegram botu ile mesaj gönderme. Yalnızca dışarıya giden istekler: getMe (anahtar doğru mu), getUpdates (sohbet numarasını
/// bulmak için, sadece düğmeye basınca), sendMessage. Gelen mesajlardaki hiçbir şey komut olarak çalıştırılmaz.
/// </summary>
public sealed class TelegramService(IServiceScopeFactory scopes, SettingsService settings, ILogger<TelegramService> logger)
{
    private const string KEnabled = "Telegram.Enabled", KToken = "Telegram.Token", KBot = "Telegram.BotName", KChats = "Telegram.Chats",
        KAt = "Telegram.LastSentAt", KError = "Telegram.LastError";
    private static readonly byte[] Entropy = "Hanci.Telegram.v1"u8.ToArray();
    private static readonly Regex TokenRx = new(@"^\d{5,15}:[A-Za-z0-9_-]{30,64}$");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int MaxChats = 10;

    // ---------- Ayarlar ----------

    private async Task<Dictionary<string, string>> ReadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HanciDbContext>().Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith("Telegram.")).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
    }

    private async Task WriteAsync(IReadOnlyDictionary<string, string?> values, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        foreach (var (key, value) in values)
        {
            var row = await db.Settings.FindAsync([key], ct);
            if (value is null) { if (row is not null) db.Settings.Remove(row); }
            else if (row is null) db.Settings.Add(new Setting { Key = key, Value = value });
            else row.Value = value;
        }
        await db.SaveChangesAsync(ct);
    }

    private static List<TelegramChatDto> Chats(Dictionary<string, string> v)
    {
        try { return JsonSerializer.Deserialize<List<TelegramChatDto>>(v.GetValueOrDefault(KChats, "[]"), Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task<TelegramSettingsDto> GetSettingsAsync(CancellationToken ct)
    {
        var v = await ReadAsync(ct);
        return new TelegramSettingsDto(v.GetValueOrDefault(KEnabled) == "1", !string.IsNullOrEmpty(v.GetValueOrDefault(KToken)),
            v.GetValueOrDefault(KBot) is { Length: > 0 } b ? b : null, Chats(v),
            DateTimeOffset.TryParse(v.GetValueOrDefault(KAt), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null,
            v.GetValueOrDefault(KError) is { Length: > 0 } e ? e : null);
    }

    public async Task SaveSettingsAsync(SaveTelegramRequest r, CancellationToken ct)
    {
        var chats = r.Chats.DistinctBy(c => c.Id).Select(c => c with { Name = Clip(c.Name, 60) }).ToList();
        if (chats.Count > MaxChats) throw new BusinessException($"En fazla {MaxChats} alıcı eklenebilir.");
        var values = new Dictionary<string, string?> { [KChats] = JsonSerializer.Serialize(chats, Json) };

        var hasToken = !string.IsNullOrEmpty((await ReadAsync(ct)).GetValueOrDefault(KToken));
        if (r.Token is { Length: > 0 } raw)
        {
            var token = raw.Trim();
            if (!TokenRx.IsMatch(token)) throw new BusinessException("Bot anahtarı geçersiz görünüyor. BotFather'ın verdiği anahtarın tamamını yapıştırın (123456789:ABC... biçiminde).");
            var me = await CallAsync<TgUser>(token, "getMe", null, ct)
                     ?? throw new BusinessException("Telegram bu anahtarı tanımadı. Anahtarı BotFather'dan yeniden kopyalayın.");
            values[KToken] = MachineSecret.Protect(token, Entropy);
            values[KBot] = me.Username is { Length: > 0 } u ? "@" + u : me.FirstName;
            hasToken = true;
        }
        else if (r.Token is { Length: 0 })
        {
            values[KToken] = null; values[KBot] = null; hasToken = false;
        }
        if (r.Enabled && (!hasToken || chats.Count == 0)) throw new BusinessException("Gün sonu mesajı için bot anahtarı ve en az bir alıcı gerekli.");
        values[KEnabled] = r.Enabled && hasToken ? "1" : "0";
        await WriteAsync(values, ct);
    }

    // ---------- Telegram ----------

    private async Task<string> TokenAsync(CancellationToken ct) =>
        MachineSecret.Unprotect((await ReadAsync(ct)).GetValueOrDefault(KToken), Entropy)
        ?? throw new BusinessException("Bot anahtarı kayıtlı değil (veya başka bir bilgisayardan taşınmış). Anahtarı yeniden girin.");

    /// <summary>Bota yazan kişileri ve eklendiği grupları listeler (son 24 saat). Kişi önce bota bir mesaj atmalı.</summary>
    public async Task<TelegramFindChatsResult> FindChatsAsync(CancellationToken ct)
    {
        var updates = await CallAsync<List<TgUpdate>>(await TokenAsync(ct), "getUpdates", new { limit = 100, allowed_updates = new[] { "message", "my_chat_member" } }, ct)
                      ?? throw new BusinessException("Telegram'a ulaşılamadı. İnternet bağlantısını kontrol edin.");
        var chats = updates.Select(u => u.Message?.Chat ?? u.MyChatMember?.Chat).OfType<TgChat>()
            .DistinctBy(c => c.Id)
            .Select(c => new TelegramChatDto(c.Id, Clip(ChatName(c), 60)))
            .ToList();
        return new(chats, chats.Count == 0
            ? "Kimse bulunamadı. Telegram'da botunuzu açıp \"Başlat\"a basın (veya herhangi bir mesaj yazın), sonra tekrar deneyin."
            : $"{chats.Count} sohbet bulundu. Tanımadığınız biri varsa listeden kaldırın.");
    }

    public async Task<string> SendTestAsync(CancellationToken ct)
    {
        var name = await settings.GetAsync(SettingKeys.RestaurantName, ct);
        var sent = await SendAllAsync($"✅ {name}: Hancı Telegram bağlantısı çalışıyor. Gün kapanınca özet buraya gelecek.", ct);
        return $"Deneme mesajı {sent} alıcıya gönderildi.";
    }

    /// <summary>Gün kapandı: açıksa rapor arka planda gönderilir (gün kapatma beklemez, hata kapatmayı engellemez).</summary>
    public void DayClosed(DayReportDto report) => _ = Task.Run(async () =>
    {
        try
        {
            if ((await ReadAsync(CancellationToken.None)).GetValueOrDefault(KEnabled) != "1") return;
            var text = TelegramReport.DayEnd(await settings.GetAsync(SettingKeys.RestaurantName), report);
            await SendAllAsync(text, CancellationToken.None);
        }
        catch (Exception ex) { logger.LogWarning("Telegram gün sonu mesajı gönderilemedi: {Error}", ex.Message); }
    });

    private async Task<int> SendAllAsync(string text, CancellationToken ct)
    {
        var v = await ReadAsync(ct);
        var chats = Chats(v);
        if (chats.Count == 0) throw new BusinessException("Alıcı yok. Önce \"Alıcıları Bul\" ile kendinizi ekleyin.");
        var token = await TokenAsync(ct);
        var errors = new List<string>();
        var sent = 0;
        foreach (var c in chats)
        {
            try
            {
                await CallAsync<JsonElement>(token, "sendMessage", new { chat_id = c.Id, text, disable_web_page_preview = true }, ct, throwOnError: true);
                sent++;
            }
            catch (BusinessException ex) { errors.Add($"{c.Name}: {ex.Message}"); }
        }
        var error = errors.Count == 0 ? null : string.Join(" · ", errors);
        await WriteAsync(new Dictionary<string, string?>
        {
            [KAt] = sent > 0 ? DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) : v.GetValueOrDefault(KAt),
            [KError] = error,
        }, ct);
        if (sent == 0) throw new BusinessException("Mesaj gönderilemedi: " + error);
        return sent;
    }

    /// <summary>Telegram Bot API çağrısı. Anahtar adresin içindedir: hata mesajlarına ve kayıtlara asla yazılmaz.</summary>
    private static async Task<T?> CallAsync<T>(string token, string method, object? body, CancellationToken ct, bool throwOnError = false)
    {
        TgResponse<T>? res;
        try
        {
            using var resp = await Http.PostAsJsonAsync($"https://api.telegram.org/bot{token}/{method}", body ?? new { }, Json, ct);
            res = await resp.Content.ReadFromJsonAsync<TgResponse<T>>(Json, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            throw new BusinessException("Telegram'a ulaşılamadı. İnternet bağlantısını kontrol edin.");
        }
        if (res is { Ok: true }) return res.Result;
        if (!throwOnError) return default;
        var desc = res?.Description ?? "bilinmeyen hata";
        throw new BusinessException(desc.Replace(token, "***") switch
        {
            var d when d.Contains("chat not found", StringComparison.OrdinalIgnoreCase) => "sohbet bulunamadı (kişi botu başlatmamış)",
            var d when d.Contains("blocked", StringComparison.OrdinalIgnoreCase) => "kişi botu engellemiş",
            var d when d.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) => "bot anahtarı geçersiz (BotFather'da yenilenmiş olabilir)",
            var d => d,
        });
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];

    private static string ChatName(TgChat c)
    {
        var name = c.Title ?? string.Join(' ', new[] { c.FirstName, c.LastName }.Where(x => !string.IsNullOrEmpty(x)));
        return name.Length > 0 ? name : c.Id.ToString(CultureInfo.InvariantCulture);
    }

    private sealed record TgResponse<T>(bool Ok, T? Result, string? Description);
    private sealed record TgUser(long Id, [property: JsonPropertyName("first_name")] string FirstName, string? Username);
    private sealed record TgChat(long Id, string? Title, [property: JsonPropertyName("first_name")] string? FirstName, [property: JsonPropertyName("last_name")] string? LastName);
    private sealed record TgMessage(TgChat? Chat);
    private sealed record TgMemberUpdate(TgChat? Chat);
    private sealed record TgUpdate(TgMessage? Message, [property: JsonPropertyName("my_chat_member")] TgMemberUpdate? MyChatMember);
}

/// <summary>Windows DPAPI (bilgisayara bağlı): veritabanı yedeği başka yere gitse de gizli değer açılamaz.</summary>
public static class MachineSecret
{
    public static string Protect(string value, byte[] entropy)
    {
        if (!OperatingSystem.IsWindows()) throw new BusinessException("Anahtar saklama yalnızca Windows'ta desteklenir.");
        return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), entropy, DataProtectionScope.LocalMachine));
    }

    public static string? Unprotect(string? stored, byte[] entropy)
    {
        if (string.IsNullOrEmpty(stored) || !OperatingSystem.IsWindows()) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), entropy, DataProtectionScope.LocalMachine)); }
        catch (Exception) { return null; }
    }
}
