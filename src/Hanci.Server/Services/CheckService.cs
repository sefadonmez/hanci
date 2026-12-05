using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Hanci.Server.Printing;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// Adisyonla ilgili tüm işlemler. Her işlem: kilit al → yükle → kuralları uygula → yeniden hesapla →
/// işlem kaydı → tek SaveChanges → tüm ekranlara bildir.
/// </summary>
public sealed class CheckService(
    HanciDbContext db,
    CurrentUser user,
    AuthService auth,
    AuditService audit,
    SettingsService settings,
    CashService cash,
    KeyedLock locks,
    PrintQueue printQueue,
    Notifier notifier,
    CustomerAccountService accounts,
    ReceiptPrinter receipts,
    StockService stock,
    ILogger<CheckService> logger)
{
    private const decimal Tolerance = 0.005m;

    // ── Okuma ─────────────────────────────────────────────────────

    public async Task<CheckDto> GetAsync(Guid checkId, CancellationToken ct)
    {
        var check = await LoadAsync(checkId, ct);
        return check.ToDto(await PaidQuantitiesAsync(checkId, ct));
    }

    public async Task<List<CheckDto>> GetOpenNonTableAsync(CancellationToken ct)
    {
        var ids = await db.Checks.Where(c => c.Status == CheckStatus.Open && c.TableId == null)
            .OrderBy(c => c.OpenedAt).Select(c => c.Id).ToListAsync(ct);
        var result = new List<CheckDto>();
        foreach (var id in ids) result.Add(await GetAsync(id, ct));
        return result;
    }

    private async Task<Check> LoadAsync(Guid checkId, CancellationToken ct) =>
        await db.Checks
            .Include(c => c.Items).ThenInclude(i => i.Modifiers)
            .Include(c => c.Discounts)
            .Include(c => c.Payments).ThenInclude(p => p.PaymentMethod)
            .Include(c => c.Table)
            .Include(c => c.Waiter)
            .Include(c => c.Customer)
            .Include(c => c.PlannedPaymentMethod)
            .Include(c => c.Courier)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == checkId, ct)
        ?? throw new NotFoundException("Adisyon");

    private async Task<Dictionary<Guid, decimal>> PaidQuantitiesAsync(Guid checkId, CancellationToken ct) =>
        await db.Payments.Where(p => p.CheckId == checkId && p.Status == PaymentStatus.Valid)
            .SelectMany(p => p.Allocations)
            .GroupBy(a => a.CheckItemId)
            .Select(g => new { g.Key, Qty = g.Sum(a => a.Quantity) })
            .ToDictionaryAsync(x => x.Key, x => x.Qty, ct);

    private static void EnsureOpen(Check check)
    {
        if (check.Status != CheckStatus.Open) throw new BusinessException("Bu adisyon kapanmış. Ekranı yenileyin.");
    }

    /// <summary>Hesapla, kaydet, bildir. Tüm yazma işlemleri buradan geçer.</summary>
    private async Task<CheckDto> CommitAsync(Check check, CancellationToken ct, bool tablesChanged = true)
    {
        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));
        var kitchen = db.ChangeTracker.Entries<KitchenTicket>().Any(e => e.State == EntityState.Added);
        await db.SaveChangesAsync(ct);
        await notifier.CheckChangedAsync(check.Id, tablesChanged);
        if (kitchen) await notifier.KitchenChangedAsync();
        await stock.NotifyIfChangedAsync();
        return check.ToDto(await PaidQuantitiesAsync(check.Id, ct));
    }

    // ── Masa açma ─────────────────────────────────────────────────

    public async Task<CheckDto> OpenAsync(OpenCheckRequest request, CancellationToken ct)
    {
        if (request.GuestCount < 1) throw new BusinessException("Kişi sayısı en az 1 olmalı.");
        var type = (OrderType)request.OrderType;
        Guid? priceListId = null;

        if (type == OrderType.DineIn)
        {
            if (request.TableId is not { } tableId) throw new BusinessException("Masa seçilmedi.");
            using var _ = await locks.AcquireAsync(tableId, ct);

            var table = await db.Tables.Include(t => t.Area).FirstOrDefaultAsync(t => t.Id == tableId && t.IsActive, ct)
                ?? throw new NotFoundException("Masa");
            var existing = await db.Checks.Where(c => c.TableId == tableId && c.Status == CheckStatus.Open)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
            if (existing is { } openId) return await GetAsync(openId, ct); // zaten açık: o adisyonu göster

            priceListId = table.Area?.PriceListId;
            return await CreateAsync(type, tableId, request.GuestCount, priceListId, null, ct);
        }

        return await CreateAsync(type, null, request.GuestCount, priceListId, request.Delivery, ct);
    }

    private async Task<CheckDto> CreateAsync(OrderType type, Guid? tableId, int guests, Guid? priceListId, DeliveryInfo? delivery, CancellationToken ct)
    {
        var info = type == OrderType.DineIn ? null : await ValidateDeliveryAsync(type, delivery, ct);
        var day = await cash.GetOrOpenDayAsync(ct);
        priceListId ??= await db.PriceLists.Where(p => p.IsDefault).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct)
            ?? throw new BusinessException("Varsayılan fiyat listesi tanımlı değil (Yönetim > Fiyat Listeleri).");

        var check = new Check
        {
            CheckNo = await cash.NextCheckNoAsync(day.Id, ct),
            BusinessDayId = day.Id,
            OrderType = type,
            TableId = tableId,
            PriceListId = priceListId.Value,
            GuestCount = guests,
            WaiterId = user.Id,
        };
        if (info is not null) await ApplyDeliveryAsync(check, info, isNewOrder: true, ct);
        db.Checks.Add(check);
        audit.Log("Check.Opened", nameof(Check), check.Id, new { check.CheckNo, TableId = tableId, guests });
        await db.SaveChangesAsync(ct);
        await notifier.CheckChangedAsync(check.Id, tablesChanged: true);
        return await GetAsync(check.Id, ct);
    }

    // ── Ürün ekleme ve gönderme ──────────────────────────────────

    public async Task<CheckDto> AddItemsAsync(Guid checkId, AddItemsRequest request, CancellationToken ct)
    {
        if (request.Items.Count == 0 && !request.SendNow) throw new BusinessException("Eklenecek ürün yok.");
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);

        var productIds = request.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await db.Products
            .Include(p => p.Portions).ThenInclude(p => p.Prices)
            .Include(p => p.ModifierGroups).ThenInclude(g => g.ModifierGroup!).ThenInclude(g => g.Modifiers)
            .AsSplitQuery()
            .Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var defaultPriceListId = await db.PriceLists.Where(p => p.IsDefault).Select(p => p.Id).FirstOrDefaultAsync(ct);
        var schedules = await FloorMenuService.SchedulesAsync(db, ct);
        var now = DateTime.Now;
        // Menü paketinin içindeki ürün veya seçilen paket içeceği tükendiyse satılamaz
        var soldOutParts = (await db.ComboComponents.AsNoTracking()
                .Where(c => productIds.Contains(c.ComboProductId) && (c.Product!.IsSoldOut || !c.Product.IsActive || c.Product.DeletedAt != null))
                .Select(c => new { c.ComboProductId, c.Product!.Name }).ToListAsync(ct))
            .GroupBy(c => c.ComboProductId).ToDictionary(g => g.Key, g => g.First().Name);
        var requestedModifiers = request.Items.SelectMany(i => i.ModifierIds).Distinct().ToList();
        var soldOutLinked = requestedModifiers.Count == 0 ? [] : await db.Modifiers.AsNoTracking()
            .Where(m => requestedModifiers.Contains(m.Id) && m.LinkedProductId != null
                        && (m.LinkedProduct!.IsSoldOut || !m.LinkedProduct.IsActive || m.LinkedProduct.DeletedAt != null))
            .ToDictionaryAsync(m => m.Id, m => m.Name, ct);

        foreach (var ni in request.Items)
        {
            if (ni.Quantity <= 0 || ni.Quantity > 999) throw new BusinessException("Miktar 0 ile 999 arasında olmalı.");
            if (!products.TryGetValue(ni.ProductId, out var product) || !product.IsActive) throw new NotFoundException("Ürün");
            if (product.IsSoldOut) throw new BusinessException($"{product.Name} tükendi.");
            if (soldOutParts.TryGetValue(product.Id, out var part)) throw new BusinessException($"{product.Name}: içindeki {part} tükendi.");
            if (ni.ModifierIds.FirstOrDefault(soldOutLinked.ContainsKey) is var lm && lm != Guid.Empty)
                throw new BusinessException($"{product.Name}: {soldOutLinked[lm]} tükendi, başka seçim yapın.");

            var portion = product.Portions.FirstOrDefault(p => p.Id == ni.PortionId && p.IsActive)
                ?? throw new BusinessException($"{product.Name} için porsiyon bulunamadı.");
            // Saatli fiyat (happy hour) geçerliyse ve üründe o listenin fiyatı varsa o fiyat kullanılır.
            var unitPrice = PriceSchedule.PriceOf(portion.Prices.ToDictionary(p => p.PriceListId, p => p.Price),
                    check.PriceListId, defaultPriceListId, schedules, now)
                ?? throw new BusinessException($"{product.Name} ({portion.Name}) için fiyat tanımlı değil.");

            var item = new CheckItem
            {
                CheckId = check.Id,
                ProductId = product.Id,
                PortionId = portion.Id,
                ProductName = product.Name,
                PortionName = portion.Name,
                Quantity = ni.Quantity,
                UnitPrice = unitPrice,
                VatRate = product.VatRate,
                Note = string.IsNullOrWhiteSpace(ni.Note) ? null : ni.Note.Trim(),
                PreparationStationId = StationRouter.Resolve(product, categories),
                WaiterId = user.Id,
            };

            ValidateAndAddModifiers(product, ni.ModifierIds, item);
            check.Items.Add(item);
            db.CheckItems.Add(item);
        }

        if (request.SendNow) await SendPendingAsync(check, ct);
        return await CommitAsync(check, ct);
    }

    /// <summary>
    /// "Aynısını tekrarla": müşterinin önceki siparişindeki ürünler bu adisyona bekleyen olarak eklenir (bugünkü fiyatlarla).
    /// Tükenen, satıştan kalkan ürünler ve artık geçersiz seçenekler atlanır.
    /// </summary>
    public async Task<CheckDto> RepeatAsync(Guid checkId, RepeatOrderRequest request, CancellationToken ct)
    {
        var source = await db.Checks.AsNoTracking()
            .Include(c => c.Items.Where(i => i.Status != CheckItemStatus.Cancelled)).ThenInclude(i => i.Modifiers)
            .AsSplitQuery().FirstOrDefaultAsync(c => c.Id == request.SourceCheckId, ct) ?? throw new NotFoundException("Önceki sipariş");
        var productIds = source.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking()
            .Include(p => p.Portions)
            .Include(p => p.ModifierGroups).ThenInclude(g => g.ModifierGroup!).ThenInclude(g => g.Modifiers)
            .AsSplitQuery().Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);

        var items = new List<NewItem>();
        foreach (var i in source.Items.OrderBy(i => i.CreatedAt))
        {
            if (!products.TryGetValue(i.ProductId, out var p) || !p.IsActive || p.DeletedAt is not null || p.IsSoldOut) continue;
            if (p.Portions.All(x => x.Id != i.PortionId || !x.IsActive)) continue;
            var allowed = p.ModifierGroups.Where(g => g.ModifierGroup is { IsActive: true })
                .SelectMany(g => g.ModifierGroup!.Modifiers.Where(m => m.IsActive)).Select(m => m.Id).ToHashSet();
            items.Add(new NewItem(i.ProductId, i.PortionId, i.Quantity, i.Modifiers.Select(m => m.ModifierId).Where(allowed.Contains).ToList(), i.Note));
        }
        if (items.Count == 0) throw new BusinessException("Önceki siparişteki ürünlerin hiçbiri şu an satışta değil.");
        try
        {
            return await AddItemsAsync(checkId, new AddItemsRequest(items, SendNow: false), ct);
        }
        catch (BusinessException ex) when (ex is not NotFoundException)
        {
            // Zorunlu seçimi değişmiş ürün varsa: kalanları tek tek eklemeyi dene
            CheckDto? last = null;
            foreach (var it in items)
            {
                try { last = await AddItemsAsync(checkId, new AddItemsRequest([it], SendNow: false), ct); }
                catch (BusinessException) { /* bu ürün atlanır */ }
            }
            if (last is null) throw;
            return last;
        }
    }

    private static void ValidateAndAddModifiers(Product product, IReadOnlyList<Guid> modifierIds, CheckItem item)
    {
        var groups = product.ModifierGroups.Select(g => g.ModifierGroup!).Where(g => g.IsActive).ToList();
        var allowed = groups.SelectMany(g => g.Modifiers.Where(m => m.IsActive)).ToDictionary(m => m.Id);

        foreach (var id in modifierIds.Distinct())
        {
            if (!allowed.TryGetValue(id, out var m)) throw new BusinessException($"{product.Name} için geçersiz seçenek.");
            item.Modifiers.Add(new CheckItemModifier { CheckItemId = item.Id, ModifierId = m.Id, Name = m.Name, PriceDelta = m.PriceDelta });
        }

        foreach (var g in groups)
        {
            var count = item.Modifiers.Count(m => g.Modifiers.Any(x => x.Id == m.ModifierId));
            if (count < g.MinSelect) throw new BusinessException($"{product.Name}: \"{g.Name}\" için en az {g.MinSelect} seçim yapın.");
            if (g.MaxSelect > 0 && count > g.MaxSelect) throw new BusinessException($"{product.Name}: \"{g.Name}\" için en fazla {g.MaxSelect} seçim yapılabilir.");
        }
    }

    public async Task<CheckDto> SendAsync(Guid checkId, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        await SendPendingAsync(check, ct);
        return await CommitAsync(check, ct);
    }

    /// <summary>
    /// Bekleyen kalemleri hazırlama yerine göre gruplar ve her yer için bir fiş oluşturur; reçetelere göre stoktan düşer.
    /// </summary>
    private async Task SendPendingAsync(Check check, CancellationToken ct)
    {
        var pending = check.Items.Where(i => i.Status == CheckItemStatus.Pending).ToList();
        if (pending.Count == 0) return;

        var routes = await TicketRoutesAsync(pending.Select(i => (i, i.Quantity)).ToList(), ct);
        foreach (var group in routes.GroupBy(r => r.StationId))
            CreateTicket(check, group.Key, TicketType.New, group);
        await stock.ConsumeForSaleAsync(pending, ct);

        var now = DateTimeOffset.UtcNow;
        foreach (var item in pending)
        {
            item.Status = CheckItemStatus.Sent;
            item.SentAt = now;
        }
        printQueue.Signal();
    }

    /// <summary>Fiş satırı: hangi hazırlama yerine, hangi kalem için, kaç adet, ne yazılacak.</summary>
    private sealed record TicketRoute(Guid StationId, CheckItem Item, decimal Quantity, string Text);

    /// <summary>
    /// Kalemlerin fiş satırları. Normal ürün kendi hazırlama yerine gider. Menü paketi içeriğine açılır
    /// (burger mutfağa, patates fritöze); ürüne bağlı seçenekler (paket içeceği) o ürünün yerine gider.
    /// </summary>
    private async Task<List<TicketRoute>> TicketRoutesAsync(IReadOnlyList<(CheckItem Item, decimal Quantity)> lines, CancellationToken ct)
    {
        var productIds = lines.Select(l => l.Item.ProductId).Distinct().ToList();
        var modifierIds = lines.SelectMany(l => l.Item.Modifiers.Select(m => m.ModifierId)).Distinct().ToList();
        var components = (await db.ComboComponents.AsNoTracking().Where(c => productIds.Contains(c.ComboProductId))
                .Include(c => c.Product).Include(c => c.Portion).OrderBy(c => c.SortOrder).ToListAsync(ct))
            .GroupBy(c => c.ComboProductId).ToDictionary(g => g.Key, g => g.ToList());
        var linked = modifierIds.Count == 0 ? [] : await db.Modifiers.AsNoTracking()
            .Where(m => modifierIds.Contains(m.Id) && m.LinkedProductId != null).Include(m => m.LinkedProduct)
            .ToDictionaryAsync(m => m.Id, ct);
        var categories = components.Count > 0 || linked.Count > 0
            ? await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct) : [];

        var routes = new List<TicketRoute>();
        foreach (var (item, qty) in lines)
        {
            var extras = item.Modifiers.Where(m => !linked.ContainsKey(m.ModifierId)).ToList();
            var note = item.Note is { } n ? $"\n  NOT: {n}" : "";
            if (components.TryGetValue(item.ProductId, out var parts))
            {
                var first = true;
                foreach (var part in parts)
                {
                    if (part.Product is null || StationRouter.Resolve(part.Product, categories) is not { } st) continue;
                    var text = part.Product.Name + (part.Portion is { Name: var pn } && pn != "Normal" ? $" ({pn})" : "") + $"  [{item.ProductName}]";
                    // Paketin seçenekleri (acılı, soğansız...) ilk içeriğin altında yazılır
                    if (first) foreach (var m in extras) text += $"\n  + {m.Name}";
                    routes.Add(new(st, item, qty * part.Quantity, text + note));
                    first = false;
                }
            }
            else if (item.PreparationStationId is { } station)
            {
                var text = item.DisplayName();
                foreach (var m in extras) text += $"\n  + {m.Name}";
                routes.Add(new(station, item, qty, text + note));
            }

            foreach (var m in item.Modifiers)
            {
                if (!linked.TryGetValue(m.ModifierId, out var lm) || lm.LinkedProduct is null) continue;
                if (StationRouter.Resolve(lm.LinkedProduct, categories) is not { } st) continue;
                routes.Add(new(st, item, qty, $"{lm.LinkedProduct.Name}  [{item.ProductName}]" + note));
            }
        }
        return routes;
    }

    private void CreateTicket(Check check, Guid stationId, TicketType type, IEnumerable<TicketRoute> lines)
    {
        var ticket = new KitchenTicket
        {
            CheckId = check.Id,
            StationId = stationId,
            Type = type,
            CreatedById = user.Id,
            PrintStatus = PrintStatus.Queued,
        };
        foreach (var line in lines)
            ticket.Lines.Add(new KitchenTicketLine { TicketId = ticket.Id, CheckItemId = line.Item.Id, Quantity = line.Quantity, Text = line.Text });
        db.KitchenTickets.Add(ticket);
    }

    /// <summary>Henüz gönderilmemiş kalem onaysız silinir (mutfak haberdar değil).</summary>
    public async Task<CheckDto> RemovePendingAsync(Guid checkId, Guid itemId, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        var item = check.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new NotFoundException("Kalem");
        if (item.Status != CheckItemStatus.Pending) throw new BusinessException("Gönderilmiş ürün silinemez, iptal edilmelidir.");
        check.Items.Remove(item);
        db.CheckItems.Remove(item);
        return await CommitAsync(check, ct);
    }

    /// <summary>Henüz gönderilmemiş kalemin adedini değiştirir (gönderilmişler için iptal/yeni ekleme kullanılır).</summary>
    public async Task<CheckDto> SetPendingQuantityAsync(Guid checkId, Guid itemId, decimal quantity, CancellationToken ct)
    {
        if (quantity <= 0 || quantity > 999) throw new BusinessException("Miktar 0 ile 999 arasında olmalı.");
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        var item = check.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new NotFoundException("Kalem");
        if (item.Status != CheckItemStatus.Pending) throw new BusinessException("Gönderilmiş ürünün adedi değiştirilemez. Yeni ekleyin veya iptal edin.");
        item.Quantity = quantity;
        return await CommitAsync(check, ct, tablesChanged: false);
    }

    // ── İptal ve ikram ────────────────────────────────────────────

    public async Task<CheckDto> CancelItemsAsync(Guid checkId, CancelItemsRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new BusinessException("İptal sebebi yazılmalı.");
        var approverId = await auth.AuthorizeAsync(Permission.CancelSentItem, request.ApproverPin, ct);

        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        var paid = await PaidQuantitiesAsync(checkId, ct);
        var now = DateTimeOffset.UtcNow;
        var cancelled = new List<(CheckItem Item, decimal Qty)>();

        foreach (var (item, qty) in SplitSelection(check, request.Items, paid, "iptal"))
        {
            item.Status = CheckItemStatus.Cancelled;
            item.CancelledAt = now;
            item.CancelledById = user.Id;
            item.ApprovedById = approverId;
            item.Reason = request.Reason.Trim();
            cancelled.Add((item, qty));
            audit.Log("Check.ItemCancelled", nameof(Check), check.Id,
                new { item.ProductName, item.PortionName, Quantity = qty, request.Reason, ApprovedBy = approverId });
        }

        // Mutfağa/bara İPTAL fişi (sadece gönderilmiş kalemler için; menü paketi içeriğine açılır)
        var cancelRoutes = await TicketRoutesAsync(cancelled.Where(c => c.Item.SentAt != null).ToList(), ct);
        foreach (var group in cancelRoutes.GroupBy(r => r.StationId))
            CreateTicket(check, group.Key, TicketType.Cancel, group);
        printQueue.Signal();

        await EnsureNotBelowPaidAsync(check, ct);
        return await CommitAsync(check, ct);
    }

    public async Task<CheckDto> ComplimentaryAsync(Guid checkId, ComplimentaryRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new BusinessException("İkram sebebi yazılmalı.");
        var approverId = await auth.AuthorizeAsync(Permission.Complimentary, request.ApproverPin, ct);

        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        var paid = await PaidQuantitiesAsync(checkId, ct);

        foreach (var (item, qty) in SplitSelection(check, request.Items, paid, "ikram"))
        {
            item.IsComplimentary = true;
            item.ApprovedById = approverId;
            item.Reason = request.Reason.Trim();
            audit.Log("Check.ItemComplimentary", nameof(Check), check.Id,
                new { item.ProductName, Quantity = qty, request.Reason, ApprovedBy = approverId });
        }

        await EnsureNotBelowPaidAsync(check, ct);
        return await CommitAsync(check, ct);
    }

    /// <summary>
    /// Seçilen miktar kalemin tamamı değilse kalemi ikiye böler (3 çaydan 1'i iptal → 2 + 1).
    /// İşlem görecek parçaları döner.
    /// </summary>
    private List<(CheckItem Item, decimal Qty)> SplitSelection(
        Check check, IReadOnlyList<ItemQuantity> selection, IReadOnlyDictionary<Guid, decimal> paid, string action)
    {
        if (selection.Count == 0) throw new BusinessException("Ürün seçilmedi.");
        var result = new List<(CheckItem, decimal)>();

        foreach (var sel in selection)
        {
            var item = check.Items.FirstOrDefault(i => i.Id == sel.ItemId) ?? throw new NotFoundException("Kalem");
            if (item.Status == CheckItemStatus.Cancelled) throw new BusinessException($"{item.ProductName} zaten iptal edilmiş.");
            if (item.IsComplimentary) throw new BusinessException($"{item.ProductName} zaten ikram edilmiş.");
            if (item.Status == CheckItemStatus.Pending && action == "iptal")
                throw new BusinessException($"{item.ProductName} henüz gönderilmedi; iptal yerine silebilirsiniz.");

            var unpaid = item.Quantity - paid.GetValueOrDefault(item.Id);
            if (sel.Quantity <= 0 || sel.Quantity > unpaid)
                throw new BusinessException($"{item.ProductName}: en fazla {unpaid:0.##} adet {action} edilebilir (ödenmiş kısım hariç).");

            result.Add((SplitOff(check, item, sel.Quantity), sel.Quantity));
        }
        return result;
    }

    /// <summary>Kalemden qty kadarını ayrı bir kalem olarak ayırır. Tamamıysa kalemin kendisi döner.</summary>
    private CheckItem SplitOff(Check check, CheckItem item, decimal qty)
    {
        if (qty == item.Quantity) return item;

        item.Quantity -= qty;
        var part = new CheckItem
        {
            CheckId = item.CheckId,
            ProductId = item.ProductId,
            PortionId = item.PortionId,
            ProductName = item.ProductName,
            PortionName = item.PortionName,
            Quantity = qty,
            UnitPrice = item.UnitPrice,
            VatRate = item.VatRate,
            Note = item.Note,
            PreparationStationId = item.PreparationStationId,
            Status = item.Status,
            WaiterId = item.WaiterId,
            CreatedAt = item.CreatedAt,
            SentAt = item.SentAt,
            TransferredFromCheckId = item.TransferredFromCheckId,
            SourceItemId = item.SourceItemId ?? item.Id,
        };
        foreach (var m in item.Modifiers)
            part.Modifiers.Add(new CheckItemModifier { CheckItemId = part.Id, ModifierId = m.ModifierId, Name = m.Name, PriceDelta = m.PriceDelta });
        check.Items.Add(part);
        db.CheckItems.Add(part);
        return part;
    }

    private async Task EnsureNotBelowPaidAsync(Check check, CancellationToken ct)
    {
        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));
        if (check.Total + Tolerance < check.PaidTotal)
            throw new BusinessException("Bu işlemden sonra hesap, alınmış ödemenin altına düşüyor. Önce ödemeyi iptal edin.");
    }

    // ── İndirim ───────────────────────────────────────────────────

    public async Task<CheckDto> AddDiscountAsync(Guid checkId, DiscountRequest request, CancellationToken ct)
    {
        if (request.Type == DiscountTypeDto.Percent && request.Value is <= 0 or > 100)
            throw new BusinessException("İndirim yüzdesi 0 ile 100 arasında olmalı.");
        if (request.Type == DiscountTypeDto.Amount && request.Value <= 0)
            throw new BusinessException("İndirim tutarı 0'dan büyük olmalı.");
        var approverId = await auth.AuthorizeAsync(Permission.ApplyDiscount, request.ApproverPin, ct);

        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);

        var discount = new CheckDiscount
        {
            CheckId = check.Id,
            Type = (DiscountType)request.Type,
            Value = request.Value,
            Reason = request.Reason?.Trim(),
            AppliedById = user.Id,
            ApprovedById = approverId,
        };
        check.Discounts.Add(discount);
        db.Add(discount);
        audit.Log("Check.DiscountAdded", nameof(Check), check.Id, new { request.Type, request.Value, request.Reason, ApprovedBy = approverId });

        await EnsureNotBelowPaidAsync(check, ct);
        return await CommitAsync(check, ct);
    }

    public async Task<CheckDto> RemoveDiscountAsync(Guid checkId, Guid discountId, ApprovalRequest request, CancellationToken ct)
    {
        var approverId = await auth.AuthorizeAsync(Permission.ApplyDiscount, request.ApproverPin, ct);
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        var discount = check.Discounts.FirstOrDefault(d => d.Id == discountId) ?? throw new NotFoundException("İndirim");
        check.Discounts.Remove(discount);
        db.Remove(discount);
        audit.Log("Check.DiscountRemoved", nameof(Check), check.Id, new { discount.Type, discount.Value, ApprovedBy = approverId });
        return await CommitAsync(check, ct);
    }

    // ── Adisyon bilgisi ───────────────────────────────────────────

    public async Task<CheckDto> UpdateAsync(Guid checkId, UpdateCheckRequest request, CancellationToken ct)
    {
        if (request.GuestCount < 1 || request.GuestCount > 500) throw new BusinessException("Kişi sayısı 1 ile 500 arasında olmalı.");
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        check.GuestCount = request.GuestCount;
        check.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        return await CommitAsync(check, ct);
    }

    // ── Paket servis / gel-al müşteri bilgisi ─────────────────────

    public async Task<List<CustomerDto>> SearchCustomersAsync(string? query, CancellationToken ct)
    {
        var q = (query ?? "").Trim();
        if (q.Length < 2) return [];
        var phone = Mapping.PhoneSearchKey(q);
        var customers = db.Customers.AsNoTracking().Where(c => c.DeletedAt == null);
        customers = phone.Length >= 3
            ? customers.Where(c => c.Phone.Contains(phone))
            : customers.Where(c => EF.Functions.ILike(c.Name, "%" + q + "%"));
        return (await customers.OrderByDescending(c => c.LastOrderAt).Take(10).ToListAsync(ct)).Select(c => c.ToDto()).ToList();
    }

    /// <summary>
    /// Müşteri bilgisini değiştirir. Masada da müşteri seçilebilir (puan kazanması veya veresiye için);
    /// masada sadece telefon zorunludur, adres istenmez.
    /// </summary>
    public async Task<CheckDto> UpdateDeliveryAsync(Guid checkId, DeliveryInfo request, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        if (check.Payments.Any(p => p.Status == PaymentStatus.Valid && p.PaymentMethod?.Kind is PaymentKind.OnAccount or PaymentKind.Loyalty)
            && Mapping.NormalizePhone(request.Phone) != check.CustomerPhone)
            throw new BusinessException("Bu hesaba müşterinin puanı veya veresiyesiyle ödeme yapılmış. Müşteriyi değiştirmek için önce o ödemeyi iptal edin.");
        var info = await ValidateDeliveryAsync(check.OrderType, request, ct);
        await ApplyDeliveryAsync(check, info, isNewOrder: false, ct);
        audit.Log("Check.DeliveryUpdated", nameof(Check), check.Id, new { check.CheckNo, check.CustomerName, check.DeliveryAddress });
        return await CommitAsync(check, ct);
    }

    /// <summary>Paket yola çıktı: kurye ve saat kaydedilir (geri almak için kurye boş gönderilir).</summary>
    public async Task<CheckDto> DispatchAsync(Guid checkId, DispatchRequest request, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        if (check.OrderType != OrderType.Delivery) throw new BusinessException("Sadece paket servis siparişi yola çıkabilir.");
        if (check.Items.Any(i => i.Status == CheckItemStatus.Pending))
            throw new BusinessException("Mutfağa gönderilmemiş ürün var. Önce GÖNDER'e basın.");
        if (check.DispatchedAt is null)
        {
            if (request.CourierId is { } courierId && !await db.Users.AnyAsync(u => u.Id == courierId && u.IsActive, ct))
                throw new NotFoundException("Kurye");
            check.DispatchedAt = DateTimeOffset.UtcNow;
            check.CourierId = request.CourierId;
            await db.Entry(check).Reference(c => c.Courier).LoadAsync(ct);
            audit.Log("Check.Dispatched", nameof(Check), check.Id, new { check.CheckNo, check.CustomerName, CourierId = request.CourierId });
        }
        else
        {
            check.DispatchedAt = null;
            check.CourierId = null;
            check.Courier = null;
            audit.Log("Check.DispatchUndone", nameof(Check), check.Id, new { check.CheckNo });
        }
        return await CommitAsync(check, ct);
    }

    private sealed record ValidDelivery(string? Name, string? Phone, string? Address, string? Directions, Guid? PaymentMethodId, decimal? ChangeFor, bool? Consent);

    private async Task<ValidDelivery> ValidateDeliveryAsync(OrderType type, DeliveryInfo? d, CancellationToken ct)
    {
        static string? Clean(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim() is var t && t.Length > max ? t[..max] : s.Trim();
        var name = Clean(d?.Name, 200);
        var phone = Mapping.NormalizePhone(d?.Phone);
        var address = Clean(d?.Address, 1000);

        if (phone.Length > 0 && phone.Length is < 7 or > 15) throw new BusinessException("Telefon numarası geçersiz.");
        if (type == OrderType.DineIn && phone.Length == 0) throw new BusinessException("Masaya müşteri eklemek için telefon numarası yazın.");
        if (type == OrderType.Delivery)
        {
            if (phone.Length == 0) throw new BusinessException("Paket serviste telefon numarası zorunlu.");
            if (name is null) throw new BusinessException("Paket serviste müşteri adı zorunlu.");
            if (address is null) throw new BusinessException("Paket serviste adres zorunlu.");
        }
        if (d?.PaymentMethodId is { } pm && !await db.PaymentMethods.AnyAsync(m => m.Id == pm && m.IsActive, ct))
            throw new NotFoundException("Ödeme tipi");
        if (d?.ChangeFor is < 0) throw new BusinessException("Para üstü tutarı geçersiz.");
        return new ValidDelivery(name, phone.Length == 0 ? null : phone, address, Clean(d?.Directions, 500), d?.PaymentMethodId,
            d?.ChangeFor is > 0 ? d.ChangeFor : null, d?.Consent);
    }

    /// <summary>Adisyona yazar; telefon varsa müşteri kartını bulur veya açar ve güncel adresi kaydeder.</summary>
    private async Task ApplyDeliveryAsync(Check check, ValidDelivery d, bool isNewOrder, CancellationToken ct)
    {
        check.CustomerName = d.Name;
        check.CustomerPhone = d.Phone;
        check.DeliveryAddress = d.Address;
        check.DeliveryDirections = d.Directions;
        check.PlannedPaymentMethodId = d.PaymentMethodId;
        check.PlannedPaymentMethod = d.PaymentMethodId is { } pm ? await db.PaymentMethods.FindAsync([pm], ct) : null;
        check.ChangeFor = d.ChangeFor;

        if (d.Phone is null) { check.CustomerId = null; check.Customer = null; return; }
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Phone == d.Phone && c.DeletedAt == null, ct);
        if (customer is null)
        {
            customer = new Customer { Name = d.Name ?? "Müşteri", Phone = d.Phone };
            db.Customers.Add(customer);
        }
        if (d.Name is not null) customer.Name = d.Name;
        if (d.Consent is { } consent) customer.ConsentAt = consent ? customer.ConsentAt ?? DateTimeOffset.UtcNow : null;
        if (d.Address is not null) customer.Address = d.Address;
        if (d.Directions is not null || d.Address is not null) customer.Directions = d.Directions;
        if (isNewOrder || check.CustomerId != customer.Id)
        {
            customer.OrderCount++;
            customer.LastOrderAt = DateTimeOffset.UtcNow;
        }
        check.CustomerId = customer.Id;
        check.Customer = customer;
        check.CustomerName ??= customer.Name; // masada sadece telefonla seçilen müşteri
    }

    // ── Masa taşıma, birleştirme, aktarma ────────────────────────

    public async Task<CheckDto> MoveAsync(Guid checkId, MoveTableRequest request, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.MoveTable, null, ct);
        using var _ = await locks.AcquireAsync(checkId, ct);
        using var __ = await locks.AcquireAsync(request.TargetTableId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);

        var target = await db.Tables.FirstOrDefaultAsync(t => t.Id == request.TargetTableId && t.IsActive, ct)
            ?? throw new NotFoundException("Hedef masa");
        if (await db.Checks.AnyAsync(c => c.TableId == target.Id && c.Status == CheckStatus.Open, ct))
            throw new BusinessException($"{target.Name} dolu. Birleştirmek için \"Masa Birleştir\"i kullanın.");

        var from = check.Table?.Name;
        check.TableId = target.Id;
        check.OrderType = OrderType.DineIn;
        audit.Log("Check.TableMoved", nameof(Check), check.Id, new { From = from, To = target.Name });
        return await CommitAsync(check, ct);
    }

    /// <summary>Bu adisyonun tüm kalemlerini hedef masanın açık adisyonuna taşır; bu adisyon kapanır.</summary>
    public async Task<CheckDto> MergeIntoAsync(Guid checkId, MoveTableRequest request, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.MoveTable, null, ct);
        var targetId = await db.Checks.Where(c => c.TableId == request.TargetTableId && c.Status == CheckStatus.Open)
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct)
            ?? throw new BusinessException("Hedef masada açık adisyon yok. Taşımak için \"Masa Taşı\"yı kullanın.");
        if (targetId == checkId) throw new BusinessException("Masa kendisiyle birleştirilemez.");

        // Kilitleri her zaman aynı sırada al (kilitlenme olmasın)
        var (first, second) = checkId.CompareTo(targetId) < 0 ? (checkId, targetId) : (targetId, checkId);
        using var _ = await locks.AcquireAsync(first, ct);
        using var __ = await locks.AcquireAsync(second, ct);

        var source = await LoadAsync(checkId, ct);
        var target = await LoadAsync(targetId, ct);
        EnsureOpen(source);
        EnsureOpen(target);
        if (source.Payments.Any(p => p.Status == PaymentStatus.Valid) || source.Discounts.Count > 0)
            throw new BusinessException("Ödeme veya indirim yapılmış adisyon birleştirilemez. Önce ödemeyi/indirimi kaldırın.");

        foreach (var item in source.Items.ToList())
        {
            source.Items.Remove(item);
            item.CheckId = target.Id;
            item.TransferredFromCheckId = source.Id;
            target.Items.Add(item);
        }
        target.GuestCount += source.GuestCount;
        source.Status = CheckStatus.Cancelled;
        source.ClosedAt = DateTimeOffset.UtcNow;
        source.ClosedById = user.Id;
        source.Note = $"{target.Table?.Name} masasıyla birleştirildi";

        CheckCalculator.Recalculate(source, await settings.GetPricingAsync(ct));
        audit.Log("Check.Merged", nameof(Check), target.Id, new { From = source.Table?.Name, FromCheckNo = source.CheckNo, To = target.Table?.Name });
        var dto = await CommitAsync(target, ct);
        await notifier.CheckChangedAsync(source.Id, tablesChanged: true);
        return dto;
    }

    /// <summary>Seçili kalemleri başka bir masaya aktarır (masa boşsa orada adisyon açılır).</summary>
    public async Task<CheckDto> TransferItemsAsync(Guid checkId, TransferItemsRequest request, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.MoveTable, null, ct);
        var source0 = await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == checkId, ct) ?? throw new NotFoundException("Adisyon");
        if (source0.TableId == request.TargetTableId) throw new BusinessException("Kaynak ve hedef masa aynı.");

        var targetId = await db.Checks.Where(c => c.TableId == request.TargetTableId && c.Status == CheckStatus.Open)
            .Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct)
            ?? (await OpenAsync(new OpenCheckRequest(request.TargetTableId, OrderTypeDto.DineIn, 1), ct)).Id;

        var (first, second) = checkId.CompareTo(targetId) < 0 ? (checkId, targetId) : (targetId, checkId);
        using var _ = await locks.AcquireAsync(first, ct);
        using var __ = await locks.AcquireAsync(second, ct);

        var source = await LoadAsync(checkId, ct);
        var target = await LoadAsync(targetId, ct);
        EnsureOpen(source);
        EnsureOpen(target);
        var paid = await PaidQuantitiesAsync(checkId, ct);

        var moved = new List<string>();
        foreach (var sel in request.Items)
        {
            var item = source.Items.FirstOrDefault(i => i.Id == sel.ItemId) ?? throw new NotFoundException("Kalem");
            if (item.Status == CheckItemStatus.Cancelled) throw new BusinessException("İptal edilmiş kalem aktarılamaz.");
            var unpaid = item.Quantity - paid.GetValueOrDefault(item.Id);
            if (sel.Quantity <= 0 || sel.Quantity > unpaid)
                throw new BusinessException($"{item.ProductName}: en fazla {unpaid:0.##} adet aktarılabilir.");

            var part = SplitOff(source, item, sel.Quantity);
            source.Items.Remove(part);
            part.CheckId = target.Id;
            part.TransferredFromCheckId = source.Id;
            target.Items.Add(part);
            moved.Add($"{sel.Quantity:0.##} x {part.DisplayName()}");
        }

        await EnsureNotBelowPaidAsync(source, ct);
        CheckCalculator.Recalculate(target, await settings.GetPricingAsync(ct));
        audit.Log("Check.ItemsTransferred", nameof(Check), source.Id, new { To = target.Table?.Name, Items = moved });

        // Her şey aktarıldıysa ve ödeme yoksa kaynak masa boşalır (boş adisyonla "dolu" görünmesin).
        if (source.Items.All(i => i.Status == CheckItemStatus.Cancelled) && source.Payments.All(p => p.Status != PaymentStatus.Valid))
        {
            source.Status = CheckStatus.Cancelled;
            source.ClosedAt = DateTimeOffset.UtcNow;
            source.ClosedById = user.Id;
            source.Note = $"Tüm ürünler {target.Table?.Name} masasına aktarıldı";
        }
        var dto = await CommitAsync(source, ct);
        await notifier.CheckChangedAsync(target.Id, tablesChanged: true);
        return dto;
    }

    // ── Ödeme ─────────────────────────────────────────────────────

    public async Task<ShareResponse> ShareAsync(Guid checkId, ShareRequest request, CancellationToken ct)
    {
        var check = await LoadAsync(checkId, ct);
        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));
        var selection = request.Items.Select(s => (check.Items.FirstOrDefault(i => i.Id == s.ItemId) ?? throw new NotFoundException("Kalem"), s.Quantity));
        return new ShareResponse(Math.Min(CheckCalculator.ShareOf(check, selection), CheckCalculator.Remaining(check)));
    }

    public async Task<CheckDto> PayAsync(Guid checkId, PaymentRequest request, CancellationToken ct)
    {
        await auth.AuthorizeAsync(Permission.TakePayment, null, ct);
        if (request.Amount <= 0) throw new BusinessException("Ödeme tutarı 0'dan büyük olmalı.");
        if (request.Tip is < 0) throw new BusinessException("Bahşiş negatif olamaz.");

        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        if (check.Items.Any(i => i.Status == CheckItemStatus.Pending))
            throw new BusinessException("Gönderilmemiş ürünler var. Önce gönderin veya silin.");

        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));
        var remaining = CheckCalculator.Remaining(check);
        if (request.Amount > remaining + Tolerance)
            throw new BusinessException($"Ödeme, kalan tutardan ({remaining:N2} ₺) fazla olamaz. Para üstü için \"Alınan\" alanını kullanın.");

        var method = await db.PaymentMethods.FirstOrDefaultAsync(m => m.Id == request.PaymentMethodId && m.IsActive, ct)
            ?? throw new NotFoundException("Ödeme tipi");
        var tip = CheckCalculator.Round(request.Tip ?? 0);
        if (method.Kind is PaymentKind.OnAccount or PaymentKind.Loyalty)
        {
            if (check.Customer is null) throw new BusinessException($"\"{method.Name}\" için önce hesaba müşteri ekleyin (Müşteri düğmesi).");
            if (tip > 0) throw new BusinessException("Bahşiş, veresiye veya puanla alınamaz.");
            if (request.ReceivedAmount is not null) throw new BusinessException("Para üstü sadece nakit ödemede hesaplanır.");
        }
        var approverId = method.Kind == PaymentKind.OnAccount
            ? await auth.AuthorizeAsync(Permission.ManageCustomerAccounts, request.ApproverPin, ct)
            : (Guid?)null;
        var session = await cash.GetSessionForPaymentAsync(ct);

        var payment = new Payment
        {
            CheckId = check.Id,
            PaymentMethodId = method.Id,
            PaymentMethod = method,
            CashSessionId = session.Id,
            Amount = CheckCalculator.Round(request.Amount),
            TipAmount = tip,
            UserId = user.Id,
        };
        if (request.ReceivedAmount is { } received)
        {
            if (method.Kind != PaymentKind.Cash) throw new BusinessException("Para üstü sadece nakit ödemede hesaplanır.");
            if (received < payment.Amount + tip) throw new BusinessException("Alınan tutar, ödeme ve bahşiş toplamından az olamaz.");
            payment.ReceivedAmount = received;
            payment.ChangeAmount = received - payment.Amount - tip;
        }

        var customer = check.Customer;
        if (method.Kind == PaymentKind.OnAccount && customer is not null)
        {
            if (customer.CreditLimit <= 0)
                throw new BusinessException($"{customer.Name} için veresiye limiti tanımlı değil. Müşteriler > Hesap ekranından limit verin.");
            if (customer.AccountBalance + payment.Amount > customer.CreditLimit + Tolerance)
                throw new BusinessException($"Veresiye limiti aşılıyor. Borç: {customer.AccountBalance:N2} ₺, limit: {customer.CreditLimit:N2} ₺.");
            accounts.Post(customer, CustomerLedger.Account, CustomerTransactionType.Sale, payment.Amount, check.Id, payment.Id, $"Adisyon #{check.CheckNo}");
        }
        if (method.Kind == PaymentKind.Loyalty && customer is not null)
        {
            if (payment.Amount > customer.LoyaltyPoints + Tolerance)
                throw new BusinessException($"{customer.Name} müşterisinin puanı yetersiz ({customer.LoyaltyPoints:N2} puan).");
            accounts.Post(customer, CustomerLedger.Points, CustomerTransactionType.PointsSpent, -payment.Amount, check.Id, payment.Id, $"Adisyon #{check.CheckNo}");
        }

        if (request.Items is { Count: > 0 } items)
        {
            var paid = await PaidQuantitiesAsync(checkId, ct);
            foreach (var sel in items)
            {
                var item = check.Items.FirstOrDefault(i => i.Id == sel.ItemId) ?? throw new NotFoundException("Kalem");
                if (sel.Quantity <= 0 || sel.Quantity > item.Quantity - paid.GetValueOrDefault(item.Id))
                    throw new BusinessException($"{item.ProductName} için ödenecek miktar geçersiz (daha önce ödenmiş olabilir).");
                payment.Allocations.Add(new PaymentAllocation { PaymentId = payment.Id, CheckItemId = item.Id, Quantity = sel.Quantity });
            }
        }

        check.Payments.Add(payment);
        db.Payments.Add(payment);
        audit.Log("Check.Payment", nameof(Check), check.Id, new { Method = method.Name, payment.Amount, Tip = tip, ApprovedBy = approverId });

        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));
        if (CheckCalculator.Remaining(check) <= Tolerance) await CloseAsync(check, ct);
        var dto = await CommitAsync(check, ct);
        if (method.Kind == PaymentKind.Cash) await OpenDrawerAfterCashAsync(ct);
        return dto;
    }

    /// <summary>Nakit alınınca çekmece açılır (ayar açıksa). Açılamazsa ödeme yine geçerlidir; ekranda uyarı çıkar.</summary>
    private async Task OpenDrawerAfterCashAsync(CancellationToken ct)
    {
        if (await settings.GetAsync(SettingKeys.OpenDrawerOnCash, ct) != "1" || user.TerminalId is not { } terminal) return;
        try
        {
            await receipts.OpenDrawerAsync(terminal, ct);
        }
        catch (Exception ex) when (ex is IOException or BusinessException or InvalidOperationException or PlatformNotSupportedException)
        {
            logger.LogWarning("Çekmece açılamadı: {Message}", ex.Message);
        }
    }

    private async Task CloseAsync(Check check, CancellationToken ct)
    {
        check.Status = CheckStatus.Paid;
        check.ClosedAt = DateTimeOffset.UtcNow;
        check.ClosedById = user.Id;
        audit.Log("Check.Closed", nameof(Check), check.Id, new { check.CheckNo, check.Total });
        await accounts.EarnPointsAsync(check, ct);
    }

    /// <summary>
    /// Ödemesi tamamlanmış ama kapanmamış (örn. tamamı ikram, tutar 0) adisyonu kapatır
    /// ya da hiç ürünü kalmamış adisyonu iptal eder.
    /// </summary>
    public async Task<CheckDto> CloseAsync(Guid checkId, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        EnsureOpen(check);
        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));

        if (check.Items.Any(i => i.Status == CheckItemStatus.Pending))
            throw new BusinessException("Gönderilmemiş ürünler var. Önce gönderin veya silin.");

        var hasLiveItems = check.Items.Any(i => i.Status != CheckItemStatus.Cancelled);
        if (!hasLiveItems && check.PaidTotal == 0)
        {
            check.Status = CheckStatus.Cancelled;
            check.ClosedAt = DateTimeOffset.UtcNow;
            check.ClosedById = user.Id;
            audit.Log("Check.Voided", nameof(Check), check.Id, new { check.CheckNo, Reason = "Boş adisyon" });
        }
        else if (CheckCalculator.Remaining(check) <= Tolerance)
        {
            await CloseAsync(check, ct);
        }
        else
        {
            throw new BusinessException($"Hesapta {CheckCalculator.Remaining(check):N2} ₺ ödenmemiş tutar var.");
        }
        return await CommitAsync(check, ct);
    }

    public async Task<CheckDto> VoidPaymentAsync(Guid checkId, Guid paymentId, ApprovalRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new BusinessException("İptal sebebi yazılmalı.");
        var approverId = await auth.AuthorizeAsync(Permission.ReopenCheck, request.ApproverPin, ct);

        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        var payment = check.Payments.FirstOrDefault(p => p.Id == paymentId) ?? throw new NotFoundException("Ödeme");
        if (payment.Status == PaymentStatus.Voided) throw new BusinessException("Bu ödeme zaten iptal edilmiş.");

        var day = await db.BusinessDays.AsNoTracking().FirstAsync(d => d.Id == check.BusinessDayId, ct);
        if (day.Status == BusinessDayStatus.Closed) throw new BusinessException("Gün sonu alınmış bir güne ait ödeme iptal edilemez.");

        payment.Status = PaymentStatus.Voided;
        payment.VoidedAt = DateTimeOffset.UtcNow;
        payment.VoidedById = approverId;
        payment.VoidReason = request.Reason.Trim();

        // Veresiye / puanla ödeme iptal edilirse müşteri hesabı geri alınır.
        if (check.Customer is { } customer && payment.PaymentMethod?.Kind is PaymentKind.OnAccount or PaymentKind.Loyalty)
        {
            var ledger = payment.PaymentMethod.Kind == PaymentKind.OnAccount ? CustomerLedger.Account : CustomerLedger.Points;
            var amount = ledger == CustomerLedger.Account ? -payment.Amount : payment.Amount;
            accounts.Post(customer, ledger, CustomerTransactionType.Reversal, amount, check.Id, payment.Id, $"Adisyon #{check.CheckNo} ödemesi iptal");
        }

        if (check.Status == CheckStatus.Paid)
        {
            // Masa bu arada başkasına açıldıysa veritabanı (tek açık adisyon kuralı) yeniden açmaya izin vermez.
            check.Status = CheckStatus.Open;
            check.ClosedAt = null;
            check.ClosedById = null;
            await accounts.ReverseEarnedPointsAsync(check, ct);
        }
        audit.Log("Check.PaymentVoided", nameof(Check), check.Id,
            new { payment.Amount, Method = payment.PaymentMethod?.Name, request.Reason, ApprovedBy = approverId });
        return await CommitAsync(check, ct);
    }

    // ── Hesap fişi ────────────────────────────────────────────────

    public async Task<CheckDto> PrintBillAsync(Guid checkId, ReceiptPrinter receipts, CancellationToken ct)
    {
        using var _ = await locks.AcquireAsync(checkId, ct);
        var check = await LoadAsync(checkId, ct);
        CheckCalculator.Recalculate(check, await settings.GetPricingAsync(ct));
        await receipts.PrintBillAsync(check, user.RequireTerminal(), ct);
        check.BillPrintedAt ??= DateTimeOffset.UtcNow;
        audit.Log("Check.BillPrinted", nameof(Check), check.Id, new { check.CheckNo, check.Total });
        return await CommitAsync(check, ct);
    }

    // ── Kapanmış adisyonlar (gün içi) ─────────────────────────────

    public async Task<List<CheckDto>> GetClosedTodayAsync(CancellationToken ct)
    {
        var day = await cash.GetOpenDayAsync(ct);
        if (day is null) return [];
        var ids = await db.Checks.Where(c => c.BusinessDayId == day.Id && c.Status != CheckStatus.Open)
            .OrderByDescending(c => c.ClosedAt).Select(c => c.Id).Take(200).ToListAsync(ct);
        var result = new List<CheckDto>();
        foreach (var id in ids) result.Add(await GetAsync(id, ct));
        return result;
    }
}
