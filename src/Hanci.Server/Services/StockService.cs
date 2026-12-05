using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Stok, reçete, maliyet ve kâr.
/// Bakiye = stok hareketlerinin toplamı. Satışta (ürün mutfağa gönderilince) reçeteye göre düşülür;
/// stok kalemi satırı değiştirilmez, böylece aynı anda gönderilen siparişler birbirine takılmaz.
/// Ortalama maliyet sadece alış ve üretimde güncellenir.
/// </summary>
public sealed class StockService(HanciDbContext db, CurrentUser user, AuditService audit, Notifier notifier)
{
    // ── Stok kalemleri ────────────────────────────────────────────

    public async Task<List<StockItemDto>> ItemsAsync(CancellationToken ct)
    {
        var items = await db.StockItems.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(x => x.Name).ToListAsync(ct);
        var balances = await BalancesAsync(null, ct);
        var recipeCounts = await db.RecipeLines.Where(r => r.SemiFinishedItemId != null)
            .GroupBy(r => r.SemiFinishedItemId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return items.Select(x => new StockItemDto(x.Id, x.Name, (StockUnitDto)x.Unit, x.IsSemiFinished, balances.GetValueOrDefault(x.Id),
            x.CriticalQuantity, x.AverageUnitCost, x.RecipeYield, x.IsActive, recipeCounts.GetValueOrDefault(x.Id))).ToList();
    }

    /// <summary>Kritik seviyenin altına düşen (kritik miktarı girilmiş) aktif kalem sayısı: ana menüde uyarı.</summary>
    public async Task<int> CriticalCountAsync(CancellationToken ct)
    {
        var items = await db.StockItems.AsNoTracking().Where(x => x.DeletedAt == null && x.IsActive && x.CriticalQuantity > 0)
            .Select(x => new { x.Id, x.CriticalQuantity }).ToListAsync(ct);
        if (items.Count == 0) return 0;
        var balances = await BalancesAsync(items.Select(x => x.Id).ToList(), ct);
        return items.Count(x => balances.GetValueOrDefault(x.Id) <= x.CriticalQuantity);
    }

    private async Task<Dictionary<Guid, decimal>> BalancesAsync(IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        var q = db.StockMovements.AsQueryable();
        if (ids is not null) q = q.Where(m => ids.Contains(m.StockItemId));
        return await q.GroupBy(m => m.StockItemId).Select(g => new { g.Key, Sum = g.Sum(m => m.Quantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
    }

    public async Task<Guid> SaveItemAsync(SaveStockItemRequest dto, CancellationToken ct)
    {
        var name = dto.Name?.Trim() ?? "";
        if (name.Length == 0) throw new BusinessException("Stok kalemi adı boş olamaz.");
        if (name.Length > 100) throw new BusinessException("Stok kalemi adı en fazla 100 karakter olabilir.");
        if (dto.CriticalQuantity < 0) throw new BusinessException("Kritik miktar negatif olamaz.");
        if (dto.RecipeYield <= 0) throw new BusinessException("Tarif verimi sıfırdan büyük olmalı.");
        if (await db.StockItems.AnyAsync(x => x.DeletedAt == null && x.Id != dto.Id && x.Name.ToLower() == name.ToLower(), ct))
            throw new BusinessException($"\"{name}\" adında bir stok kalemi zaten var.");

        var item = dto.Id == Guid.Empty ? null : await db.StockItems.FirstOrDefaultAsync(x => x.Id == dto.Id && x.DeletedAt == null, ct);
        if (dto.Id != Guid.Empty && item is null) throw new NotFoundException("Stok kalemi");
        if (item is not null && item.Unit != (StockUnit)dto.Unit && await db.StockMovements.AnyAsync(m => m.StockItemId == item.Id, ct))
            throw new BusinessException($"{item.Name}: hareketi olan kalemin birimi değiştirilemez (eski miktarlar yanlış okunur). Yeni kalem açın.");
        if (item is not null && item.IsSemiFinished && !dto.IsSemiFinished && await db.RecipeLines.AnyAsync(r => r.SemiFinishedItemId == item.Id, ct))
            throw new BusinessException($"{item.Name}: tarifi olan ara ürün, tarifi silinmeden hammaddeye çevrilemez.");
        if (item is not null && !item.IsSemiFinished && dto.IsSemiFinished
            && await db.RecipeLines.AnyAsync(r => r.StockItemId == item.Id && r.SemiFinishedItemId != null, ct))
            throw new BusinessException($"{item.Name} başka bir ara ürünün tarifinde kullanılıyor; ara ürün yapılamaz.");

        item ??= db.StockItems.Add(new StockItem { Name = name }).Entity;
        item.Name = name;
        item.Unit = (StockUnit)dto.Unit;
        item.IsSemiFinished = dto.IsSemiFinished;
        item.CriticalQuantity = dto.CriticalQuantity;
        item.RecipeYield = dto.RecipeYield;
        item.IsActive = dto.IsActive;
        audit.Log("Stock.ItemSaved", nameof(StockItem), item.Id, new { item.Name, dto.Unit, dto.CriticalQuantity, dto.IsActive });
        await db.SaveChangesAsync(ct);
        await notifier.StockChangedAsync();
        return item.Id;
    }

    public async Task<string> DeleteItemAsync(Guid id, CancellationToken ct)
    {
        var item = await db.StockItems.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Stok kalemi");
        var usedIn = await db.RecipeLines.Where(r => r.StockItemId == id)
            .Select(r => r.ProductId != null
                ? db.Products.Where(p => p.Id == r.ProductId).Select(p => p.Name).FirstOrDefault()
                : db.StockItems.Where(s => s.Id == r.SemiFinishedItemId).Select(s => s.Name).FirstOrDefault())
            .Distinct().Take(5).ToListAsync(ct);
        if (usedIn.Count > 0)
            throw new BusinessException($"{item.Name} şu reçetelerde kullanılıyor: {string.Join(", ", usedIn)}. Önce reçetelerden çıkarın.");

        await db.Modifiers.Where(m => m.StockItemId == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.StockItemId, (Guid?)null), ct);
        if (await db.StockMovements.AnyAsync(m => m.StockItemId == id, ct))
        {
            // Geçmiş hareketler (maliyet raporu) bozulmasın: kalem gizlenir
            item.DeletedAt = DateTimeOffset.UtcNow;
            item.IsActive = false;
            item.Name = $"{item.Name} (silindi {DateTime.Now:dd.MM.yy HH:mm})";
            if (item.Name.Length > 100) item.Name = item.Name[..100];
        }
        else
        {
            db.RecipeLines.RemoveRange(db.RecipeLines.Where(r => r.SemiFinishedItemId == id));
            db.StockItems.Remove(item);
        }
        audit.Log("Stock.ItemDeleted", nameof(StockItem), id, new { item.Name });
        await db.SaveChangesAsync(ct);
        await notifier.StockChangedAsync();
        return "Stok kalemi silindi.";
    }

    // ── Reçeteler ─────────────────────────────────────────────────

    public async Task<RecipeDto> ProductRecipeAsync(Guid productId, CancellationToken ct) =>
        new(await db.RecipeLines.AsNoTracking().Where(r => r.ProductId == productId).OrderBy(r => r.Id)
            .Select(r => new RecipeLineDto(r.StockItemId, r.Quantity, r.WastePercent)).ToListAsync(ct));

    public async Task<RecipeDto> ItemRecipeAsync(Guid stockItemId, CancellationToken ct) =>
        new(await db.RecipeLines.AsNoTracking().Where(r => r.SemiFinishedItemId == stockItemId).OrderBy(r => r.Id)
            .Select(r => new RecipeLineDto(r.StockItemId, r.Quantity, r.WastePercent)).ToListAsync(ct));

    public async Task SaveProductRecipeAsync(Guid productId, RecipeDto dto, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId && p.DeletedAt == null, ct) ?? throw new NotFoundException("Ürün");
        await ValidateLinesAsync(dto, null, ct);
        db.RecipeLines.RemoveRange(db.RecipeLines.Where(r => r.ProductId == productId));
        foreach (var l in Merge(dto.Lines))
            db.RecipeLines.Add(new RecipeLine { ProductId = productId, StockItemId = l.StockItemId, Quantity = l.Quantity, WastePercent = l.WastePercent });
        audit.Log("Stock.RecipeSaved", nameof(Product), productId, new { product.Name, Lines = dto.Lines.Count });
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveItemRecipeAsync(Guid stockItemId, RecipeDto dto, CancellationToken ct)
    {
        var item = await db.StockItems.FirstOrDefaultAsync(x => x.Id == stockItemId && x.DeletedAt == null, ct) ?? throw new NotFoundException("Stok kalemi");
        if (!item.IsSemiFinished) throw new BusinessException($"{item.Name} ara ürün değil; tarif sadece ara ürünlere girilir.");
        await ValidateLinesAsync(dto, item, ct);
        db.RecipeLines.RemoveRange(db.RecipeLines.Where(r => r.SemiFinishedItemId == stockItemId));
        foreach (var l in Merge(dto.Lines))
            db.RecipeLines.Add(new RecipeLine { SemiFinishedItemId = stockItemId, StockItemId = l.StockItemId, Quantity = l.Quantity, WastePercent = l.WastePercent });
        audit.Log("Stock.RecipeSaved", nameof(StockItem), stockItemId, new { item.Name, Lines = dto.Lines.Count });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Aynı malzeme iki satırda girildiyse birleştirilir.</summary>
    private static IEnumerable<RecipeLineDto> Merge(IEnumerable<RecipeLineDto> lines) =>
        lines.GroupBy(l => (l.StockItemId, l.WastePercent)).Select(g => new RecipeLineDto(g.Key.StockItemId, g.Sum(l => l.Quantity), g.Key.WastePercent));

    private async Task ValidateLinesAsync(RecipeDto dto, StockItem? semiOwner, CancellationToken ct)
    {
        if (dto.Lines.Count > 200) throw new BusinessException("Reçetede en fazla 200 satır olabilir.");
        var ids = dto.Lines.Select(l => l.StockItemId).Distinct().ToList();
        var items = await db.StockItems.AsNoTracking().Where(x => ids.Contains(x.Id) && x.DeletedAt == null).ToDictionaryAsync(x => x.Id, ct);
        foreach (var l in dto.Lines)
        {
            if (!items.TryGetValue(l.StockItemId, out var si)) throw new NotFoundException("Stok kalemi");
            if (l.Quantity <= 0) throw new BusinessException($"{si.Name}: miktar sıfırdan büyük olmalı.");
            if (l.Quantity > 1_000_000) throw new BusinessException($"{si.Name}: miktar çok büyük.");
            if (l.WastePercent is < 0 or >= 100) throw new BusinessException($"{si.Name}: fire yüzdesi 0 ile 99 arasında olmalı.");
            // Ara ürün tarifine ara ürün girmez: döngü (A, B'yi; B, A'yı içerir) olmasın
            if (semiOwner is not null && si.IsSemiFinished)
                throw new BusinessException($"{semiOwner.Name} tarifine ara ürün ({si.Name}) eklenemez; hammaddeleri girin.");
        }
    }

    // ── Maliyet ───────────────────────────────────────────────────

    /// <summary>Ürünlerin porsiyon maliyetleri (güncel ortalama maliyetle) ve varsayılan fiyat listesindeki fiyatları.</summary>
    public async Task<List<ProductCostDto>> CostsAsync(CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().Where(p => p.DeletedAt == null)
            .Include(p => p.Portions.Where(x => x.IsActive)).ThenInclude(x => x.Prices)
            .Include(p => p.Category)
            .AsSplitQuery().OrderBy(p => p.Category!.SortOrder).ThenBy(p => p.SortOrder).ThenBy(p => p.Name).ToListAsync(ct);
        var defaultList = await db.PriceLists.Where(p => p.IsDefault).Select(p => p.Id).FirstOrDefaultAsync(ct);
        var ctx = await ConsumptionDataAsync(products.Select(p => p.Id).ToList(), [], ct);
        var costs = await db.StockItems.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.AverageUnitCost, ct);

        return products.Select(p => new ProductCostDto(p.Id, p.Name, p.CategoryId, p.Category?.Name ?? "",
            ctx.Recipes.ContainsKey(p.Id), ctx.Combos.ContainsKey(p.Id),
            p.Portions.OrderBy(x => x.SortOrder).Select(x => new PortionCostDto(x.Id, x.Name,
                Cost(StockConsumption.For(p.Id, x.RecipeMultiplier, 1, [], ctx.Recipes, ctx.Combos), costs),
                x.Prices.FirstOrDefault(pr => pr.PriceListId == defaultList)?.Price, p.VatRate)).ToList())).ToList();
    }

    private static decimal Cost(Dictionary<Guid, decimal> use, IReadOnlyDictionary<Guid, decimal> unitCosts) =>
        Math.Round(use.Sum(kv => kv.Value * unitCosts.GetValueOrDefault(kv.Key)), 2);

    private sealed record ConsumptionData(
        Dictionary<Guid, IReadOnlyList<RecipeUse>> Recipes,
        Dictionary<Guid, IReadOnlyList<ComboPart>> Combos,
        Dictionary<Guid, ModifierUse> Modifiers);

    /// <summary>Verilen ürünlerin (ve paket içeriklerinin, seçeneklere bağlı ürünlerin) reçeteleri.</summary>
    private async Task<ConsumptionData> ConsumptionDataAsync(IReadOnlyCollection<Guid> productIds, IReadOnlyCollection<Guid> modifierIds, CancellationToken ct)
    {
        var combos = (await db.ComboComponents.AsNoTracking().Where(c => productIds.Contains(c.ComboProductId))
                .Select(c => new { c.ComboProductId, c.ProductId, c.Quantity, Multiplier = c.Portion!.RecipeMultiplier }).ToListAsync(ct))
            .GroupBy(c => c.ComboProductId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ComboPart>)g.Select(c => new ComboPart(c.ProductId, c.Multiplier, c.Quantity)).ToList());
        var modifiers = modifierIds.Count == 0 ? [] : await db.Modifiers.AsNoTracking().Where(m => modifierIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => new ModifierUse(m.StockItemId, m.StockQuantityDelta, m.LinkedProductId), ct);

        var all = productIds.Concat(combos.Values.SelectMany(v => v.Select(p => p.ProductId)))
            .Concat(modifiers.Values.Where(m => m.LinkedProductId != null).Select(m => m.LinkedProductId!.Value)).Distinct().ToList();
        var recipes = (await db.RecipeLines.AsNoTracking().Where(r => r.ProductId != null && all.Contains(r.ProductId!.Value)).ToListAsync(ct))
            .GroupBy(r => r.ProductId!.Value)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<RecipeUse>)g.Select(r => new RecipeUse(r.StockItemId, r.Quantity, r.WastePercent)).ToList());
        return new(recipes, combos, modifiers);
    }

    // ── Satışta stoktan düşme ─────────────────────────────────────

    /// <summary>
    /// Mutfağa / bara gönderilen kalemler için stok hareketi ekler (kaydetmez: adisyon işlemiyle aynı SaveChanges'te yazılır).
    /// Reçetesi olmayan ürün stoktan bir şey düşmez.
    /// </summary>
    public async Task ConsumeForSaleAsync(IReadOnlyList<CheckItem> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        var modifierIds = items.SelectMany(i => i.Modifiers.Select(m => m.ModifierId)).Distinct().ToList();
        var data = await ConsumptionDataAsync(items.Select(i => i.ProductId).Distinct().ToList(), modifierIds, ct);
        if (data.Recipes.Count == 0 && data.Modifiers.Values.All(m => m.StockItemId is null)) return;

        var portionIds = items.Select(i => i.PortionId).Distinct().ToList();
        var multipliers = await db.ProductPortions.AsNoTracking().Where(p => portionIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.RecipeMultiplier, ct);
        var uses = items.Select(i => (Item: i, Use: StockConsumption.For(i.ProductId, multipliers.GetValueOrDefault(i.PortionId, 1), i.Quantity,
            i.Modifiers.Select(m => data.Modifiers.GetValueOrDefault(m.ModifierId)).OfType<ModifierUse>().ToList(), data.Recipes, data.Combos))).ToList();

        var stockIds = uses.SelectMany(u => u.Use.Keys).Distinct().ToList();
        var costs = await db.StockItems.AsNoTracking().Where(s => stockIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.AverageUnitCost, ct);
        var uid = user.Id;
        foreach (var (item, use) in uses)
            foreach (var (stockItemId, qty) in use)
                db.StockMovements.Add(new StockMovement
                {
                    StockItemId = stockItemId,
                    Type = StockMovementType.Sale,
                    Quantity = -Math.Round(qty, 3),
                    UnitCost = costs.GetValueOrDefault(stockItemId),
                    ReferenceId = item.Id,
                    UserId = uid,
                });
        if (stockIds.Count > 0) _stockTouched = true;
    }

    private bool _stockTouched;

    /// <summary>Adisyon kaydedildikten sonra çağrılır: stok değiştiyse ekranlar kritik stok sayısını yeniler.</summary>
    public Task NotifyIfChangedAsync() => _stockTouched ? notifier.StockChangedAsync() : Task.CompletedTask;

    // ── Giriş / çıkış / üretim / sayım ────────────────────────────

    public async Task EntryAsync(StockEntryRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new BusinessException("Kalem girilmedi.");
        if (req.Type is not (StockMovementTypeDto.Purchase or StockMovementTypeDto.Waste or StockMovementTypeDto.Production))
            throw new BusinessException("Geçersiz işlem.");
        if (req.Type == StockMovementTypeDto.Waste && string.IsNullOrWhiteSpace(req.Note))
            throw new BusinessException("Fire / zayi sebebi yazılmalı (örn. \"bozuldu\", \"yere düştü\").");

        var ids = req.Lines.Select(l => l.StockItemId).Distinct().ToList();
        var items = await db.StockItems.Where(x => ids.Contains(x.Id) && x.DeletedAt == null).ToDictionaryAsync(x => x.Id, ct);
        var balances = await BalancesAsync(ids, ct);
        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim()[..Math.Min(req.Note.Trim().Length, 500)];
        var uid = user.Id;

        foreach (var l in req.Lines)
        {
            if (!items.TryGetValue(l.StockItemId, out var item)) throw new NotFoundException("Stok kalemi");
            if (l.Quantity <= 0) throw new BusinessException($"{item.Name}: miktar sıfırdan büyük olmalı.");
            if (l.Quantity > 100_000_000) throw new BusinessException($"{item.Name}: miktar çok büyük.");

            switch (req.Type)
            {
                case StockMovementTypeDto.Purchase:
                    if (l.TotalCost is not { } total || total < 0) throw new BusinessException($"{item.Name}: alış tutarı girilmeli.");
                    var unitCost = total / l.Quantity;
                    var balance = balances.GetValueOrDefault(item.Id);
                    item.AverageUnitCost = StockConsumption.WeightedAverage(balance, item.AverageUnitCost, l.Quantity, unitCost);
                    balances[item.Id] = balance + l.Quantity;
                    Add(item.Id, StockMovementType.Purchase, l.Quantity, unitCost, note);
                    break;

                case StockMovementTypeDto.Waste:
                    Add(item.Id, StockMovementType.Waste, -l.Quantity, item.AverageUnitCost, note);
                    balances[item.Id] = balances.GetValueOrDefault(item.Id) - l.Quantity;
                    break;

                case StockMovementTypeDto.Production:
                    if (!item.IsSemiFinished) throw new BusinessException($"{item.Name} ara ürün değil; üretim sadece ara ürünler için yapılır.");
                    var recipe = await db.RecipeLines.AsNoTracking().Where(r => r.SemiFinishedItemId == item.Id)
                        .Select(r => new RecipeUse(r.StockItemId, r.Quantity, r.WastePercent)).ToListAsync(ct);
                    if (recipe.Count == 0) throw new BusinessException($"{item.Name} için önce tarif girin (Stok Kalemleri > Tarif).");
                    var use = StockConsumption.ForProduction(l.Quantity, item.RecipeYield, recipe);
                    var useIds = use.Keys.ToList();
                    var ingredients = await db.StockItems.AsNoTracking().Where(x => useIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.AverageUnitCost, ct);
                    decimal batchCost = 0;
                    foreach (var (sid, qty) in use)
                    {
                        var c = ingredients.GetValueOrDefault(sid);
                        batchCost += qty * c;
                        Add(sid, StockMovementType.Production, -Math.Round(qty, 3), c, $"{item.Name} üretimi" + (note is null ? "" : $": {note}"));
                    }
                    var producedUnitCost = batchCost / l.Quantity;
                    var current = balances.GetValueOrDefault(item.Id);
                    item.AverageUnitCost = StockConsumption.WeightedAverage(current, item.AverageUnitCost, l.Quantity, producedUnitCost);
                    balances[item.Id] = current + l.Quantity;
                    Add(item.Id, StockMovementType.Production, l.Quantity, producedUnitCost, note);
                    break;
            }
        }

        audit.Log(req.Type switch { StockMovementTypeDto.Purchase => "Stock.Purchase", StockMovementTypeDto.Waste => "Stock.Waste", _ => "Stock.Production" },
            nameof(StockMovement), null, new { Lines = req.Lines.Count, req.Note });
        await db.SaveChangesAsync(ct);
        await notifier.StockChangedAsync();

        void Add(Guid stockItemId, StockMovementType type, decimal qty, decimal cost, string? reason) =>
            db.StockMovements.Add(new StockMovement { StockItemId = stockItemId, Type = type, Quantity = qty, UnitCost = cost, Reason = reason, UserId = uid });
    }

    public async Task<StockCountResult> CountAsync(StockCountRequest req, CancellationToken ct)
    {
        if (req.Lines.Count == 0) throw new BusinessException("Sayılan kalem yok.");
        var ids = req.Lines.Select(l => l.StockItemId).Distinct().ToList();
        if (ids.Count != req.Lines.Count) throw new BusinessException("Aynı kalem iki kez sayılmış.");
        var items = await db.StockItems.AsNoTracking().Where(x => ids.Contains(x.Id) && x.DeletedAt == null).ToDictionaryAsync(x => x.Id, ct);
        var balances = await BalancesAsync(ids, ct);
        var note = string.IsNullOrWhiteSpace(req.Note) ? "Sayım" : $"Sayım: {req.Note.Trim()}";
        if (note.Length > 500) note = note[..500];
        var uid = user.Id;
        int changed = 0; decimal loss = 0, gain = 0;

        foreach (var l in req.Lines)
        {
            if (!items.TryGetValue(l.StockItemId, out var item)) throw new NotFoundException("Stok kalemi");
            if (l.CountedQuantity < 0) throw new BusinessException($"{item.Name}: sayılan miktar negatif olamaz.");
            var diff = Math.Round(l.CountedQuantity - balances.GetValueOrDefault(item.Id), 3);
            if (diff == 0) continue;
            changed++;
            if (diff < 0) loss += -diff * item.AverageUnitCost; else gain += diff * item.AverageUnitCost;
            db.StockMovements.Add(new StockMovement
            {
                StockItemId = item.Id, Type = StockMovementType.CountAdjustment, Quantity = diff,
                UnitCost = item.AverageUnitCost, Reason = note, UserId = uid,
            });
        }
        audit.Log("Stock.Count", nameof(StockMovement), null, new { Counted = req.Lines.Count, Changed = changed, Loss = Math.Round(loss, 2), Gain = Math.Round(gain, 2) });
        await db.SaveChangesAsync(ct);
        await notifier.StockChangedAsync();
        return new(changed, Math.Round(loss, 2), Math.Round(gain, 2));
    }

    public async Task<List<StockMovementDto>> MovementsAsync(DateOnly from, DateOnly to, Guid? stockItemId, StockMovementTypeDto? type, CancellationToken ct)
    {
        if (to < from) (from, to) = (to, from);
        var (start, end) = LocalRange(from, to);
        var q = db.StockMovements.AsNoTracking().Where(m => m.CreatedAt >= start && m.CreatedAt < end);
        if (stockItemId is { } sid) q = q.Where(m => m.StockItemId == sid);
        if (type is { } t) q = q.Where(m => m.Type == (StockMovementType)t);
        return await q.OrderByDescending(m => m.CreatedAt).Take(2000)
            .Select(m => new StockMovementDto(m.Id, m.CreatedAt, m.StockItemId, m.StockItem!.Name, (StockUnitDto)m.StockItem.Unit,
                (StockMovementTypeDto)m.Type, m.Quantity, m.UnitCost, m.Reason,
                db.Users.Where(u => u.Id == m.UserId).Select(u => u.FullName).FirstOrDefault() ?? "?"))
            .ToListAsync(ct);
    }

    // ── Kâr raporu ────────────────────────────────────────────────

    /// <summary>
    /// Ödenmiş adisyonlardaki satışlar: gelir (KDV hariç, indirim dağıtılmış) ve satış anındaki maliyet.
    /// Kısmi iptal / ikram edilen kalemlerin maliyeti aile içinde (ilk kalem + ayrılanlar) adede göre paylaştırılır.
    /// </summary>
    public async Task<ProfitReportDto> ProfitAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (to < from) (from, to) = (to, from);
        var checks = await db.Checks.AsNoTracking()
            .Where(c => c.Status == CheckStatus.Paid && c.BusinessDay!.Date >= from && c.BusinessDay.Date <= to)
            .Select(c => new { c.Id, c.Subtotal, c.DiscountTotal }).ToListAsync(ct);
        var checkIds = checks.Select(c => c.Id).ToList();
        var discountShare = checks.ToDictionary(c => c.Id, c => c.Subtotal > 0 ? Math.Clamp(1 - c.DiscountTotal / c.Subtotal, 0, 1) : 1);

        var items = await db.CheckItems.AsNoTracking().Where(i => checkIds.Contains(i.CheckId) && i.SentAt != null)
            .Select(i => new { i.Id, i.CheckId, i.SourceItemId, i.ProductId, i.ProductName, i.Quantity, i.LineTotal, i.VatRate, i.Status, i.IsComplimentary })
            .ToListAsync(ct);

        // Aile: ilk kalem + ondan ayrılanlar (başka adisyona aktarılanlar dahil)
        var familyIds = items.Select(i => i.SourceItemId ?? i.Id).Distinct().ToList();
        var familyQty = await db.CheckItems.AsNoTracking().Where(i => familyIds.Contains(i.SourceItemId ?? i.Id))
            .GroupBy(i => i.SourceItemId ?? i.Id).Select(g => new { g.Key, Qty = g.Sum(i => i.Quantity) }).ToDictionaryAsync(x => x.Key, x => x.Qty, ct);
        var familyCost = await db.StockMovements.AsNoTracking()
            .Where(m => m.Type == StockMovementType.Sale && m.ReferenceId != null && familyIds.Contains(m.ReferenceId!.Value))
            .GroupBy(m => m.ReferenceId!.Value).Select(g => new { g.Key, Cost = g.Sum(m => -m.Quantity * m.UnitCost) })
            .ToDictionaryAsync(x => x.Key, x => x.Cost, ct);

        var productIds = items.Select(i => i.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, Category = p.Category!.Name }).ToDictionaryAsync(p => p.Id, p => p.Category, ct);
        var withRecipe = await db.RecipeLines.Where(r => r.ProductId != null && productIds.Contains(r.ProductId!.Value)).Select(r => r.ProductId!.Value)
            .Union(db.ComboComponents.Where(c => productIds.Contains(c.ComboProductId)).Select(c => c.ComboProductId)).ToListAsync(ct);
        var recipeSet = withRecipe.ToHashSet();

        decimal ItemCost(Guid id, Guid? source, decimal qty)
        {
            var fam = source ?? id;
            var total = familyQty.GetValueOrDefault(fam);
            return total > 0 ? familyCost.GetValueOrDefault(fam) * qty / total : 0;
        }

        decimal cancelledCost = 0, complimentaryCost = 0;
        var lines = new Dictionary<(Guid ProductId, string Name), (decimal Qty, decimal Revenue, decimal Cost)>();
        foreach (var i in items)
        {
            var cost = ItemCost(i.Id, i.SourceItemId, i.Quantity);
            if (i.Status == CheckItemStatus.Cancelled) { cancelledCost += cost; continue; }
            if (i.IsComplimentary) { complimentaryCost += cost; continue; }
            var revenue = i.LineTotal * discountShare.GetValueOrDefault(i.CheckId, 1) / (1 + i.VatRate / 100);
            var key = (i.ProductId, i.ProductName);
            var cur = lines.GetValueOrDefault(key);
            lines[key] = (cur.Qty + i.Quantity, cur.Revenue + revenue, cur.Cost + cost);
        }

        // Fire ve sayım farkı da adisyonlar gibi iş gününe göre: gün açılışından bir sonraki günün açılışına kadar
        // (gece yarısını geçen dükkânda 00:30'daki fire o günün raporuna girer)
        var (start, end) = LocalRange(from, to);
        var firstOpen = await db.BusinessDays.AsNoTracking().Where(d => d.Date >= from && d.Date <= to)
            .OrderBy(d => d.Date).Select(d => (DateTimeOffset?)d.OpenedAt).FirstOrDefaultAsync(ct);
        if (firstOpen is { } fo)
        {
            start = fo;
            end = await db.BusinessDays.AsNoTracking().Where(d => d.Date > to)
                .OrderBy(d => d.Date).Select(d => (DateTimeOffset?)d.OpenedAt).FirstOrDefaultAsync(ct) ?? DateTimeOffset.UtcNow.AddMinutes(1);
        }
        var periodMoves = await db.StockMovements.AsNoTracking()
            .Where(m => m.CreatedAt >= start && m.CreatedAt < end && (m.Type == StockMovementType.Waste || m.Type == StockMovementType.CountAdjustment))
            .GroupBy(m => m.Type).Select(g => new { g.Key, Value = g.Sum(m => m.Quantity * m.UnitCost) }).ToDictionaryAsync(x => x.Key, x => x.Value, ct);

        var result = lines.Select(kv => new ProfitLineDto(kv.Key.Name, products.GetValueOrDefault(kv.Key.ProductId) ?? "",
                kv.Value.Qty, Math.Round(kv.Value.Revenue, 2), Math.Round(kv.Value.Cost, 2), recipeSet.Contains(kv.Key.ProductId)))
            .OrderByDescending(l => l.Revenue - l.Cost).ToList();
        return new ProfitReportDto(from, to, result,
            result.Sum(l => l.Revenue), result.Sum(l => l.Cost), Math.Round(cancelledCost, 2), Math.Round(complimentaryCost, 2),
            Math.Round(-periodMoves.GetValueOrDefault(StockMovementType.Waste), 2),
            Math.Round(periodMoves.GetValueOrDefault(StockMovementType.CountAdjustment), 2),
            result.Count(l => !l.HasRecipe));
    }

    /// <summary>Yerel gün aralığı, UTC olarak (Npgsql timestamptz'ye yalnızca UTC yazar).</summary>
    private static (DateTimeOffset Start, DateTimeOffset End) LocalRange(DateOnly from, DateOnly to)
    {
        static DateTimeOffset At(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        return (At(from), At(to.AddDays(1)));
    }
}
