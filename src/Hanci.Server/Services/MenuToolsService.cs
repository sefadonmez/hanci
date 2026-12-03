using System.Globalization;
using Hanci.Contracts;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>Menüde toplu işlemler: fiyatlara zam/indirim ve Excel'den ürün aktarma.</summary>
public sealed class MenuToolsService(HanciDbContext db, AuditService audit, Notifier notifier)
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>"  ADANA  kebap " → "adana kebap": büyük/küçük harf ve boşluk farkı aynı ürün sayılır.</summary>
    internal static string Key(string? s) =>
        string.Join(' ', (s ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLower(Tr);

    /// <summary>Fiyatı istenen katına yuvarlar (5 → 237 ₺ = 235 ₺, 238 ₺ = 240 ₺).</summary>
    internal static decimal RoundPrice(decimal price, decimal roundTo) =>
        roundTo <= 0 ? CheckCalculator.Round(price) : Math.Round(price / roundTo, MidpointRounding.AwayFromZero) * roundTo;

    internal static decimal NewPrice(decimal old, BulkPriceModeDto mode, decimal value, decimal roundTo) =>
        RoundPrice(mode == BulkPriceModeDto.Percent ? old * (1 + value / 100m) : old + value, roundTo);

    // ── Toplu fiyat ───────────────────────────────────────────────

    public async Task<BulkPriceResult> BulkPriceAsync(BulkPriceRequest r, CancellationToken ct)
    {
        if (r.Value == 0) throw new BusinessException("Değişim miktarı 0 olamaz.");
        if (r.Mode == BulkPriceModeDto.Percent && r.Value is < -90 or > 500) throw new BusinessException("Yüzde -90 ile 500 arasında olmalı.");
        if (r.RoundTo is < 0 or > 1000) throw new BusinessException("Yuvarlama 0 ile 1000 ₺ arasında olmalı.");
        var list = await db.PriceLists.FirstOrDefaultAsync(p => p.Id == r.PriceListId && p.DeletedAt == null, ct) ?? throw new NotFoundException("Fiyat listesi");

        var categoryIds = await CategoryWithChildrenAsync(r.CategoryId, ct);
        var prices = await db.ProductPrices
            .Include(p => p.Portion!).ThenInclude(p => p.Product)
            .Where(p => p.PriceListId == list.Id && p.Portion!.IsActive && p.Portion.Product!.DeletedAt == null)
            .Where(p => categoryIds == null || categoryIds.Contains(p.Portion!.Product!.CategoryId))
            .ToListAsync(ct);

        var lines = new List<BulkPriceLine>();
        foreach (var price in prices.OrderBy(p => p.Portion!.Product!.Name, StringComparer.Create(Tr, true)).ThenBy(p => p.Portion!.SortOrder))
        {
            var updated = NewPrice(price.Price, r.Mode, r.Value, r.RoundTo);
            if (updated < 0) throw new BusinessException($"{price.Portion!.Product!.Name}: yeni fiyat eksiye düşüyor ({updated:N2} ₺).");
            lines.Add(new BulkPriceLine(price.Portion!.Product!.Name, price.Portion.Name, price.Price, updated));
            if (r.Apply) price.Price = updated;
        }
        if (lines.Count == 0) throw new BusinessException("Bu seçimde fiyatı olan ürün yok.");

        if (r.Apply)
        {
            audit.Log("Menu.BulkPrice", "PriceList", list.Id, new { List = list.Name, r.CategoryId, r.Mode, r.Value, r.RoundTo, Count = lines.Count });
            await db.SaveChangesAsync(ct);
            await notifier.MenuChangedAsync();
        }
        return new BulkPriceResult(lines.Count, lines, r.Apply);
    }

    /// <summary>Kategori ve tüm alt kategorileri; null = tüm menü.</summary>
    private async Task<HashSet<Guid>?> CategoryWithChildrenAsync(Guid? root, CancellationToken ct)
    {
        if (root is not { } id) return null;
        var all = await db.Categories.AsNoTracking().Where(c => c.DeletedAt == null).Select(c => new { c.Id, c.ParentId }).ToListAsync(ct);
        if (all.All(c => c.Id != id)) throw new NotFoundException("Kategori");
        var result = new HashSet<Guid> { id };
        bool added;
        do
        {
            added = false;
            foreach (var c in all)
                if (c.ParentId is { } p && result.Contains(p) && result.Add(c.Id)) added = true;
        } while (added);
        return result;
    }

    // ── Excel'den menü aktarma ────────────────────────────────────

    /// <summary>
    /// Satırlar sırayla işlenir: kategori ve ürün adıyla bulunur, yoksa açılır; porsiyonun fiyatı yazılır.
    /// Var olan ürünün sadece fiyatı (ve doluysa KDV'si) değişir; diğer bilgilerine dokunulmaz.
    /// Apply = false: hiçbir şey kaydedilmez, ne olacağı raporlanır.
    /// </summary>
    public async Task<MenuImportResult> ImportAsync(MenuImportRequest r, CancellationToken ct)
    {
        if (r.Rows.Count == 0) throw new BusinessException("Dosyada ürün satırı bulunamadı.");
        if (r.Rows.Count > 5000) throw new BusinessException("Tek seferde en fazla 5000 satır aktarılabilir.");

        var list = r.PriceListId is { } lid
            ? await db.PriceLists.FirstOrDefaultAsync(p => p.Id == lid && p.DeletedAt == null, ct) ?? throw new NotFoundException("Fiyat listesi")
            : await db.PriceLists.FirstAsync(p => p.IsDefault, ct);

        var categories = await db.Categories.Where(c => c.DeletedAt == null).ToListAsync(ct);
        var products = await db.Products.Where(p => p.DeletedAt == null)
            .Include(p => p.Portions).ThenInclude(p => p.Prices).AsSplitQuery().ToListAsync(ct);
        var stations = await db.PreparationStations.AsNoTracking().Where(s => s.DeletedAt == null).ToListAsync(ct);

        int newCategories = 0, newProducts = 0, newPortions = 0, changes = 0, unchanged = 0;
        var warnings = new List<string>();
        var seen = new HashSet<(string, string, string)>();
        var nextCategoryOrder = categories.Count == 0 ? 0 : categories.Max(c => c.SortOrder) + 1;

        foreach (var row in r.Rows)
        {
            var where = $"Satır {row.RowNo}";
            var catName = Clean(row.Category, 200);
            var prodName = Clean(row.Product, 200);
            var portionName = Clean(row.Portion, 200) ?? "Normal";
            if (catName is null || prodName is null) { warnings.Add($"{where}: kategori veya ürün adı boş, atlandı."); continue; }
            if (row.Price < 0 || row.Price > 1_000_000) { warnings.Add($"{where}: fiyat geçersiz ({row.Price}), atlandı."); continue; }
            if (row.VatRate is < 0 or > 100) { warnings.Add($"{where}: KDV oranı geçersiz ({row.VatRate}), atlandı."); continue; }
            if (!seen.Add((Key(catName), Key(prodName), Key(portionName))))
            {
                warnings.Add($"{where}: \"{prodName} ({portionName})\" dosyada birden fazla kez geçiyor, ilki kullanıldı.");
                continue;
            }

            var category = categories.FirstOrDefault(c => Key(c.Name) == Key(catName));
            if (category is null)
            {
                category = new Category { Name = catName, SortOrder = nextCategoryOrder++ };
                categories.Add(category);
                db.Categories.Add(category);
                newCategories++;
            }

            Guid? stationId = null;
            if (Clean(row.Station, 200) is { } stationName)
            {
                stationId = stations.FirstOrDefault(s => Key(s.Name) == Key(stationName))?.Id;
                if (stationId is null) warnings.Add($"{where}: \"{stationName}\" hazırlama yeri tanımlı değil; ürün kategorinin hazırlama yerini kullanacak.");
            }

            // Aynı isim başka kategorideyse de aynı ürün sayılır (kategori değiştirilmez, uyarı verilir).
            var product = products.FirstOrDefault(p => Key(p.Name) == Key(prodName) && p.CategoryId == category.Id)
                ?? products.FirstOrDefault(p => Key(p.Name) == Key(prodName));
            if (product is not null && product.CategoryId != category.Id)
                warnings.Add($"{where}: \"{prodName}\" zaten başka bir kategoride var; o ürünün fiyatı güncellendi.");
            if (product is null)
            {
                product = new Product
                {
                    Name = prodName,
                    CategoryId = category.Id,
                    VatRate = row.VatRate ?? 10,
                    PreparationStationId = stationId,
                    Description = Clean(row.Description, 1000),
                    SortOrder = products.Count(p => p.CategoryId == category.Id),
                };
                products.Add(product);
                db.Products.Add(product);
                newProducts++;
            }
            else
            {
                if (row.VatRate is { } vat && vat != product.VatRate) { product.VatRate = vat; changes++; }
                if (stationId is { } st && st != product.PreparationStationId) product.PreparationStationId = st;
            }

            var portion = product.Portions.FirstOrDefault(p => p.IsActive && Key(p.Name) == Key(portionName));
            if (portion is null)
            {
                portion = new ProductPortion { ProductId = product.Id, Name = portionName, SortOrder = product.Portions.Count(p => p.IsActive) };
                product.Portions.Add(portion);
                db.ProductPortions.Add(portion);
                newPortions++;
            }

            var price = portion.Prices.FirstOrDefault(p => p.PriceListId == list.Id);
            if (price is null)
            {
                price = new ProductPrice { PortionId = portion.Id, PriceListId = list.Id, Price = CheckCalculator.Round(row.Price) };
                portion.Prices.Add(price);
                db.ProductPrices.Add(price);
                changes++;
            }
            else if (price.Price != CheckCalculator.Round(row.Price))
            {
                price.Price = CheckCalculator.Round(row.Price);
                changes++;
            }
            else unchanged++;
        }

        if (r.Apply)
        {
            audit.Log("Menu.Imported", "PriceList", list.Id, new { List = list.Name, Rows = r.Rows.Count, newCategories, newProducts, newPortions, changes });
            await db.SaveChangesAsync(ct);
            await notifier.MenuChangedAsync();
        }
        return new MenuImportResult(newCategories, newProducts, newPortions, changes, unchanged, warnings, r.Apply);
    }

    private static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = string.Join(' ', s.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return t.Length > max ? t[..max] : t;
    }
}
