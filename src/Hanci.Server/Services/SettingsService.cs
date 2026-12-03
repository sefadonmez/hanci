using System.Globalization;
using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>settings tablosunu okur ve önbellekte tutar. Ayar değişince önbellek yenilenir.</summary>
public sealed class SettingsService(IServiceScopeFactory scopes)
{
    public static readonly IReadOnlyDictionary<string, string> Defaults = new Dictionary<string, string>
    {
        [SettingKeys.RestaurantName] = "Hancı Restoran",
        [SettingKeys.ReceiptHeader] = "",
        [SettingKeys.ReceiptFooter] = "Afiyet olsun, yine bekleriz!",
        [SettingKeys.ServiceChargePercent] = "0",
        [SettingKeys.CoverChargePerGuest] = "0",
        [SettingKeys.BackupFolder] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hanci", "Yedekler"),
        [SettingKeys.BackupTime] = "04:00",
        [SettingKeys.BackupKeepDays] = "30",
        [SettingKeys.PgDumpPath] = "",
        [SettingKeys.PrinterCodeTable] = "13",
        // GitHub Releases: "latest" her zaman en son sürümü gösterir (surum.json, imzası ve kurulum dosyası)
        [SettingKeys.UpdateUrl] = "https://github.com/sefadonmez/hanci/releases/latest/download/",
        [SettingKeys.BackupCopyFolder] = "",
        [SettingKeys.OpenDrawerOnCash] = "1",
        [SettingKeys.LoyaltyPercent] = "0",
        [SettingKeys.CallerIdKey] = "",
        [SettingKeys.StaffBonusPercent] = "0",
    };

    private volatile IReadOnlyDictionary<string, string>? _cache;

    public async Task<IReadOnlyDictionary<string, string>> GetAllAsync(CancellationToken ct = default)
    {
        if (_cache is { } cached) return cached;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HanciDbContext>();
        var stored = await db.Settings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var merged = new Dictionary<string, string>(Defaults);
        foreach (var (k, v) in stored) merged[k] = v;
        return _cache = merged;
    }

    public async Task<string> GetAsync(string key, CancellationToken ct = default) =>
        (await GetAllAsync(ct)).TryGetValue(key, out var v) ? v : "";

    public async Task<decimal> GetDecimalAsync(string key, CancellationToken ct = default) =>
        decimal.TryParse(await GetAsync(key, ct), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;

    public async Task<PricingSettings> GetPricingAsync(CancellationToken ct = default) => new(
        await GetDecimalAsync(SettingKeys.ServiceChargePercent, ct),
        await GetDecimalAsync(SettingKeys.CoverChargePerGuest, ct));

    public async Task SaveAsync(HanciDbContext db, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        foreach (var (key, value) in values)
        {
            if (!Defaults.ContainsKey(key)) throw new Infrastructure.BusinessException($"Bilinmeyen ayar: {key}");
            if (key is SettingKeys.ServiceChargePercent or SettingKeys.CoverChargePerGuest or SettingKeys.BackupKeepDays or SettingKeys.LoyaltyPercent or SettingKeys.StaffBonusPercent
                &&(!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) || n < 0))
                throw new Infrastructure.BusinessException($"Geçersiz sayı: {key} = {value} (ondalık ayıracı nokta olmalı).");
            if (key == SettingKeys.BackupTime && !TimeOnly.TryParseExact(value, "HH:mm", out _))
                throw new Infrastructure.BusinessException("Yedekleme saati SS:dd biçiminde olmalı, örn. 04:00");
            if (key == SettingKeys.OpenDrawerOnCash && value is not ("0" or "1"))
                throw new Infrastructure.BusinessException("Çekmece ayarı 0 (kapalı) veya 1 (açık) olmalı.");
            if (key == SettingKeys.LoyaltyPercent && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var lp) && lp > 50)
                throw new Infrastructure.BusinessException("Puan oranı en fazla %50 olabilir.");
            if (key == SettingKeys.CallerIdKey && value.Length is > 0 and < 12)
                throw new Infrastructure.BusinessException("Caller ID anahtarı en az 12 karakter olmalı (boş bırakılırsa dışarıdan bildirim kapalıdır).");

            var existing = await db.Settings.FindAsync([key], ct);
            if (existing is null) db.Settings.Add(new Setting { Key = key, Value = value });
            else existing.Value = value;
        }
        await db.SaveChangesAsync(ct);
        _cache = null;
    }
}
