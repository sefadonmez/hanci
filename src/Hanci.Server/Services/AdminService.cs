using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Hanci.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hanci.Server.Services;

/// <summary>
/// Yönetim ekranlarının kayıt işlemleri. Kayıtlar silinmez, pasife alınır (IsActive) —
/// geçmiş adisyonlar ve raporlar bozulmasın. Kaydet = Id boşsa ekle, doluysa güncelle.
/// </summary>
public sealed class AdminService(HanciDbContext db, AuditService audit, Notifier notifier, CurrentUser currentUser)
{
    private static string Required(string? value, string field) =>
        string.IsNullOrWhiteSpace(value) ? throw new BusinessException($"{field} boş olamaz.") : value.Trim();

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private async Task<T?> FindAsync<T>(Guid id, CancellationToken ct) where T : class =>
        id == Guid.Empty ? null : await db.Set<T>().FindAsync([id], ct) ?? throw new NotFoundException("Kayıt");

    private async Task CommitAsync(string action, Guid id, object details, CancellationToken ct, bool menu = false, bool tables = false)
    {
        audit.Log(action, action.Split('.')[0], id, details);
        await db.SaveChangesAsync(ct);
        if (menu) await notifier.MenuChangedAsync();
        if (tables) await notifier.TablesChangedAsync();
    }

    // ── Kategoriler ───────────────────────────────────────────────

    public async Task<List<AdminCategory>> CategoriesAsync(CancellationToken ct) =>
        await db.Categories.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new AdminCategory(c.Id, c.ParentId, c.Name, c.Color, c.SortOrder, c.PreparationStationId, c.IsActive)).ToListAsync(ct);

    public async Task<Guid> SaveCategoryAsync(AdminCategory dto, CancellationToken ct)
    {
        var c = await FindAsync<Category>(dto.Id, ct) ?? db.Categories.Add(new Category { Name = "" }).Entity;
        if (dto.ParentId is { } parentId)
        {
            // Döngü kontrolü: üst kategori zinciri bu kategoriye geri dönmemeli.
            var parents = await db.Categories.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.ParentId, ct);
            for (Guid? p = parentId; p is { } pid; p = parents.GetValueOrDefault(pid))
                if (pid == c.Id) throw new BusinessException("Kategori kendi alt kategorisinin altına taşınamaz.");
        }
        c.Name = Required(dto.Name, "Kategori adı");
        c.ParentId = dto.ParentId;
        c.Color = Optional(dto.Color);
        c.SortOrder = dto.SortOrder;
        c.PreparationStationId = dto.PreparationStationId;
        c.IsActive = dto.IsActive;
        await CommitAsync("Category.Saved", c.Id, dto, ct, menu: true);
        return c.Id;
    }

    // ── Ürünler ───────────────────────────────────────────────────

    public async Task<List<AdminProduct>> ProductsAsync(CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().Where(x => x.DeletedAt == null)
            .Include(p => p.Portions).ThenInclude(x => x.Prices)
            .Include(p => p.ModifierGroups)
            .Include(p => p.ComboComponents)
            .AsSplitQuery().OrderBy(p => p.SortOrder).ThenBy(p => p.Name).ToListAsync(ct);
        return products.Select(p => new AdminProduct(p.Id, p.CategoryId, p.Name, p.Description, p.ImagePath, p.PreparationStationId,
            p.VatRate, p.IsSoldOut, p.SortOrder, p.IsActive,
            p.Portions.Where(x => x.IsActive).OrderBy(x => x.SortOrder)
                .Select(x => new AdminPortion(x.Id, x.Name, x.RecipeMultiplier, x.SortOrder, x.Prices.ToDictionary(pr => pr.PriceListId, pr => pr.Price))).ToList(),
            p.ModifierGroups.OrderBy(g => g.SortOrder).Select(g => g.ModifierGroupId).ToList(),
            p.ComboComponents.OrderBy(c => c.SortOrder).Select(c => new AdminComboComponent(c.ProductId, c.PortionId, c.Quantity)).ToList())).ToList();
    }

    public async Task<Guid> SaveProductAsync(AdminProduct dto, CancellationToken ct)
    {
        if (dto.Portions.Count == 0) throw new BusinessException("Ürünün en az bir porsiyonu olmalı (örn. \"Normal\").");
        if (dto.VatRate is < 0 or > 100) throw new BusinessException("KDV oranı 0-100 arasında olmalı.");
        if (dto.Portions.Any(p => p.Prices.Values.Any(v => v < 0))) throw new BusinessException("Fiyat negatif olamaz.");
        if (dto.Portions.Any(p => p.Prices.Count == 0)) throw new BusinessException("Her porsiyonun en az bir fiyatı olmalı.");
        if (dto.Portions.Select(p => p.Name.Trim().ToLowerInvariant()).Distinct().Count() != dto.Portions.Count)
            throw new BusinessException("Aynı isimde iki porsiyon olamaz.");
        if (!await db.Categories.AnyAsync(c => c.Id == dto.CategoryId, ct)) throw new NotFoundException("Kategori");

        var p = dto.Id == Guid.Empty ? null : await db.Products
            .Include(x => x.Portions).ThenInclude(x => x.Prices)
            .Include(x => x.ModifierGroups)
            .Include(x => x.ComboComponents)
            .AsSplitQuery().FirstOrDefaultAsync(x => x.Id == dto.Id, ct);
        if (dto.Id != Guid.Empty && p is null) throw new NotFoundException("Ürün");
        p ??= db.Products.Add(new Product { Name = "" }).Entity;

        p.Name = Required(dto.Name, "Ürün adı");
        p.CategoryId = dto.CategoryId;
        p.Description = Optional(dto.Description);
        p.ImagePath = Optional(dto.ImagePath);
        p.PreparationStationId = dto.PreparationStationId;
        p.VatRate = dto.VatRate;
        p.IsSoldOut = dto.IsSoldOut;
        p.SortOrder = dto.SortOrder;
        p.IsActive = dto.IsActive;

        // Porsiyonlar: listede olmayanlar pasife alınır (eski adisyonlar onlara bağlı olabilir).
        foreach (var existing in p.Portions.Where(x => dto.Portions.All(d => d.Id != x.Id))) { existing.IsActive = false; existing.DeletedAt ??= DateTimeOffset.UtcNow; }
        foreach (var d in dto.Portions)
        {
            var portion = p.Portions.FirstOrDefault(x => x.Id == d.Id && d.Id != Guid.Empty);
            if (portion is null)
            {
                portion = new ProductPortion { ProductId = p.Id, Name = "" };
                p.Portions.Add(portion);
                db.ProductPortions.Add(portion);
            }
            portion.Name = Required(d.Name, "Porsiyon adı");
            portion.RecipeMultiplier = d.RecipeMultiplier <= 0 ? 1 : d.RecipeMultiplier;
            portion.SortOrder = d.SortOrder;
            portion.IsActive = true;

            foreach (var price in portion.Prices.Where(x => !d.Prices.ContainsKey(x.PriceListId)).ToList())
            {
                portion.Prices.Remove(price);
                db.ProductPrices.Remove(price);
            }
            foreach (var (listId, value) in d.Prices)
            {
                var price = portion.Prices.FirstOrDefault(x => x.PriceListId == listId);
                if (price is null)
                {
                    price = new ProductPrice { PortionId = portion.Id, PriceListId = listId };
                    portion.Prices.Add(price);
                    db.ProductPrices.Add(price);
                }
                price.Price = value;
            }
        }

        p.ModifierGroups.Clear();
        var order = 0;
        foreach (var gid in dto.ModifierGroupIds.Distinct())
            p.ModifierGroups.Add(new ProductModifierGroup { ProductId = p.Id, ModifierGroupId = gid, SortOrder = order++ });

        if (dto.ComboComponents is { } parts) await SetComboComponentsAsync(p, parts, ct);

        await CommitAsync("Product.Saved", p.Id, new { dto.Name, dto.IsActive, dto.IsSoldOut }, ct, menu: true);
        return p.Id;
    }

    /// <summary>
    /// Menü paketi içeriği. Paket içinde paket olmaz (iç içe paket fişte ve stokta karışıklık çıkarır);
    /// başka bir paketin içinde kullanılan ürün de paket yapılamaz.
    /// </summary>
    private async Task SetComboComponentsAsync(Product p, IReadOnlyList<AdminComboComponent> parts, CancellationToken ct)
    {
        if (parts.Count > 20) throw new BusinessException("Menü paketinde en fazla 20 ürün olabilir.");
        if (parts.Count > 0 && await db.ComboComponents.AnyAsync(c => c.ProductId == p.Id, ct))
            throw new BusinessException($"{p.Name} başka bir menü paketinin içinde kullanılıyor; kendisi paket yapılamaz.");
        var ids = parts.Select(x => x.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(x => ids.Contains(x.Id) && x.DeletedAt == null)
            .Include(x => x.Portions).Include(x => x.ComboComponents).AsSplitQuery().ToDictionaryAsync(x => x.Id, ct);
        foreach (var part in parts)
        {
            if (part.ProductId == p.Id) throw new BusinessException("Menü paketi kendisini içeremez.");
            if (!products.TryGetValue(part.ProductId, out var comp)) throw new NotFoundException("Paketteki ürün");
            if (comp.ComboComponents.Count > 0) throw new BusinessException($"{comp.Name} de bir menü paketi; paketin içine paket konamaz.");
            if (comp.Portions.All(x => x.Id != part.PortionId)) throw new BusinessException($"{comp.Name} için porsiyon bulunamadı.");
            if (part.Quantity is <= 0 or > 99) throw new BusinessException($"{comp.Name}: adet 0 ile 99 arasında olmalı.");
        }
        db.ComboComponents.RemoveRange(p.ComboComponents);
        p.ComboComponents.Clear();
        var i = 0;
        foreach (var part in parts)
        {
            var c = new ComboComponent { ComboProductId = p.Id, ProductId = part.ProductId, PortionId = part.PortionId, Quantity = part.Quantity, SortOrder = i++ };
            p.ComboComponents.Add(c);
            db.ComboComponents.Add(c);
        }
    }

    /// <summary>"Tükendi" hızlı aç/kapa: garson ekranından da yapılabilir.</summary>
    public async Task SetSoldOutAsync(Guid productId, bool soldOut, CancellationToken ct)
    {
        var p = await db.Products.FindAsync([productId], ct) ?? throw new NotFoundException("Ürün");
        p.IsSoldOut = soldOut;
        await CommitAsync(soldOut ? "Product.SoldOut" : "Product.Available", p.Id, new { p.Name }, ct, menu: true);
    }

    // ── Seçenek grupları ──────────────────────────────────────────

    public async Task<List<AdminModifierGroup>> ModifierGroupsAsync(CancellationToken ct) =>
        (await db.ModifierGroups.AsNoTracking().Where(x => x.DeletedAt == null).Include(g => g.Modifiers).OrderBy(g => g.Name).ToListAsync(ct))
        .Select(g => new AdminModifierGroup(g.Id, g.Name, g.MinSelect, g.MaxSelect, g.IsActive,
            g.Modifiers.Where(m => m.DeletedAt == null).OrderBy(m => m.SortOrder)
                .Select(m => new AdminModifier(m.Id, m.Name, m.PriceDelta, m.SortOrder, m.IsActive, m.LinkedProductId, m.StockItemId, m.StockQuantityDelta)).ToList()))
        .ToList();

    public async Task<Guid> SaveModifierGroupAsync(AdminModifierGroup dto, CancellationToken ct)
    {
        if (dto.MinSelect < 0 || dto.MaxSelect < 0) throw new BusinessException("Seçim sayıları negatif olamaz.");
        if (dto.MaxSelect > 0 && dto.MinSelect > dto.MaxSelect) throw new BusinessException("En az seçim, en fazla seçimden büyük olamaz.");

        var g = dto.Id == Guid.Empty ? null : await db.ModifierGroups.Include(x => x.Modifiers).FirstOrDefaultAsync(x => x.Id == dto.Id, ct);
        if (dto.Id != Guid.Empty && g is null) throw new NotFoundException("Seçenek grubu");
        g ??= db.ModifierGroups.Add(new ModifierGroup { Name = "" }).Entity;

        var linkedIds = dto.Modifiers.Where(m => m.LinkedProductId != null).Select(m => m.LinkedProductId!.Value).Distinct().ToList();
        var linkedProducts = await db.Products.AsNoTracking().Where(x => linkedIds.Contains(x.Id) && x.DeletedAt == null)
            .Select(x => new { x.Id, x.Name, IsCombo = x.ComboComponents.Any() }).ToDictionaryAsync(x => x.Id, ct);
        var stockIds = dto.Modifiers.Where(m => m.StockItemId != null).Select(m => m.StockItemId!.Value).Distinct().ToList();
        var stockCount = await db.StockItems.CountAsync(x => stockIds.Contains(x.Id) && x.DeletedAt == null, ct);
        if (stockCount != stockIds.Count) throw new NotFoundException("Stok kalemi");
        foreach (var d in dto.Modifiers)
        {
            if (d.LinkedProductId is { } lp && (!linkedProducts.TryGetValue(lp, out var lpi) || lpi.IsCombo))
                throw new BusinessException($"{d.Name}: bağlanan ürün bulunamadı veya bir menü paketi.");
            if (d.StockItemId is null && d.StockQuantityDelta != 0) throw new BusinessException($"{d.Name}: stok miktarı için stok kalemi seçin.");
            if (Math.Abs(d.StockQuantityDelta) > 1_000_000) throw new BusinessException($"{d.Name}: stok miktarı çok büyük.");
        }

        g.Name = Required(dto.Name, "Grup adı");
        g.MinSelect = dto.MinSelect;
        g.MaxSelect = dto.MaxSelect;
        g.IsActive = dto.IsActive;

        foreach (var existing in g.Modifiers.Where(x => dto.Modifiers.All(d => d.Id != x.Id))) { existing.IsActive = false; existing.DeletedAt ??= DateTimeOffset.UtcNow; }
        foreach (var d in dto.Modifiers)
        {
            var m = g.Modifiers.FirstOrDefault(x => x.Id == d.Id && d.Id != Guid.Empty);
            if (m is null)
            {
                m = new Modifier { GroupId = g.Id, Name = "" };
                g.Modifiers.Add(m);
                db.Modifiers.Add(m);
            }
            m.Name = Required(d.Name, "Seçenek adı");
            m.PriceDelta = d.PriceDelta;
            m.SortOrder = d.SortOrder;
            m.IsActive = d.IsActive;
            m.LinkedProductId = d.LinkedProductId;
            m.StockItemId = d.StockItemId;
            m.StockQuantityDelta = d.StockItemId is null ? 0 : d.StockQuantityDelta;
        }
        await CommitAsync("ModifierGroup.Saved", g.Id, new { dto.Name }, ct, menu: true);
        return g.Id;
    }

    // ── Salonlar ve masalar ───────────────────────────────────────

    public async Task<List<AdminArea>> AreasAsync(CancellationToken ct) =>
        await db.Areas.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(a => a.SortOrder).ThenBy(a => a.Name)
            .Select(a => new AdminArea(a.Id, a.Name, a.SortOrder, a.PriceListId, a.IsActive)).ToListAsync(ct);

    public async Task<Guid> SaveAreaAsync(AdminArea dto, CancellationToken ct)
    {
        var a = await FindAsync<Area>(dto.Id, ct) ?? db.Areas.Add(new Area { Name = "" }).Entity;
        a.Name = Required(dto.Name, "Salon adı");
        a.SortOrder = dto.SortOrder;
        a.PriceListId = dto.PriceListId;
        a.IsActive = dto.IsActive;
        await CommitAsync("Area.Saved", a.Id, dto, ct, tables: true);
        return a.Id;
    }

    public async Task<List<AdminTable>> TablesAsync(CancellationToken ct) =>
        await db.Tables.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(t => t.Name)
            .Select(t => new AdminTable(t.Id, t.AreaId, t.Name, t.Capacity, t.PosX, t.PosY, t.Width, t.Height, (TableShapeDto)t.Shape, t.IsActive))
            .ToListAsync(ct);

    public async Task<Guid> SaveTableAsync(AdminTable dto, CancellationToken ct)
    {
        if (dto.Capacity < 1) throw new BusinessException("Kapasite en az 1 olmalı.");
        if (!await db.Areas.AnyAsync(a => a.Id == dto.AreaId, ct)) throw new NotFoundException("Salon");
        var t = await FindAsync<DiningTable>(dto.Id, ct) ?? db.Tables.Add(new DiningTable { Name = "" }).Entity;
        if (!dto.IsActive && t.IsActive && await db.Checks.AnyAsync(c => c.TableId == t.Id && c.Status == CheckStatus.Open, ct))
            throw new BusinessException("Açık adisyonu olan masa pasife alınamaz.");
        t.AreaId = dto.AreaId;
        t.Name = Required(dto.Name, "Masa adı");
        t.Capacity = dto.Capacity;
        t.PosX = dto.PosX;
        t.PosY = dto.PosY;
        t.Width = Math.Max(40, dto.Width);
        t.Height = Math.Max(40, dto.Height);
        t.Shape = (TableShape)dto.Shape;
        t.IsActive = dto.IsActive;
        await CommitAsync("Table.Saved", t.Id, new { dto.Name, dto.AreaId, dto.IsActive }, ct, tables: true);
        return t.Id;
    }

    /// <summary>Hızlı kurulum: bir salona "1..N" numaralı masaları ızgara düzeninde ekler.</summary>
    public async Task AddTablesAsync(Guid areaId, int count, string prefix, CancellationToken ct)
    {
        if (count is < 1 or > 200) throw new BusinessException("1 ile 200 arasında masa eklenebilir.");
        if (!await db.Areas.AnyAsync(a => a.Id == areaId, ct)) throw new NotFoundException("Salon");
        var existing = await db.Tables.Where(t => t.AreaId == areaId && t.DeletedAt == null).Select(t => t.Name).ToListAsync(ct);
        var start = existing.Count;
        var n = 1;
        for (var i = 0; i < count; i++)
        {
            string name;
            do name = $"{prefix}{n++}".Trim(); while (existing.Contains(name));
            existing.Add(name);
            var index = start + i;
            db.Tables.Add(new DiningTable { AreaId = areaId, Name = name, PosX = 20 + index % 8 * 130, PosY = 20 + index / 8 * 130 });
        }
        await CommitAsync("Table.BulkAdded", areaId, new { count, prefix }, ct, tables: true);
    }

    // ── Personel ve roller ────────────────────────────────────────

    public async Task<List<AdminUser>> UsersAsync(CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(u => u.FullName)
            .Select(u => new AdminUser(u.Id, u.FullName, u.Username, u.RoleId, u.IsActive, null, null)).ToListAsync(ct);

    public async Task<Guid> SaveUserAsync(AdminUser dto, CancellationToken ct)
    {
        var u = await FindAsync<User>(dto.Id, ct);
        if (u is null)
        {
            if (string.IsNullOrEmpty(dto.NewPin)) throw new BusinessException("Yeni personel için PIN belirlenmeli.");
            u = db.Users.Add(new User { FullName = "", Username = "", PinHash = "" }).Entity;
        }
        if (dto.NewPin is { Length: > 0 } pin)
        {
            if (!SecretHasher.IsValidPin(pin)) throw new BusinessException("PIN 4-6 haneli ve sadece rakam olmalı.");
            await PinDirectory.EnsureUniqueAsync(db, pin, dto.Id == Guid.Empty ? null : dto.Id, ct);
            u.PinHash = SecretHasher.Hash(pin);
        }
        if (dto.NewPassword is { Length: > 0 } password)
        {
            if (password.Length < 6) throw new BusinessException("Şifre en az 6 karakter olmalı.");
            u.PasswordHash = SecretHasher.Hash(password);
        }
        if (!await db.Roles.AnyAsync(r => r.Id == dto.RoleId, ct)) throw new NotFoundException("Rol");

        u.FullName = Required(dto.FullName, "Ad soyad");
        u.Username = Required(dto.Username, "Kullanıcı adı").ToLowerInvariant();
        u.RoleId = dto.RoleId;
        u.IsActive = dto.IsActive;

        await EnsureAdminRemainsAsync(ct);
        await CommitAsync("User.Saved", u.Id, new { dto.FullName, dto.RoleId, dto.IsActive, PinChanged = dto.NewPin is { Length: > 0 } }, ct);
        return u.Id;
    }

    public async Task<List<AdminRole>> RolesAsync(CancellationToken ct) =>
        (await db.Roles.AsNoTracking().Where(x => x.DeletedAt == null).Include(r => r.Permissions).OrderBy(r => r.Name).ToListAsync(ct))
        .Select(r => new AdminRole(r.Id, r.Name, r.Permissions.Select(p => p.Permission.ToString()).ToList())).ToList();

    public async Task<Guid> SaveRoleAsync(AdminRole dto, CancellationToken ct)
    {
        var permissions = dto.Permissions.Distinct().Select(p => Enum.TryParse<Permission>(p, out var perm)
            ? perm : throw new BusinessException($"Bilinmeyen yetki: {p}")).ToList();

        var r = dto.Id == Guid.Empty ? null : await db.Roles.Include(x => x.Permissions).FirstOrDefaultAsync(x => x.Id == dto.Id, ct);
        if (dto.Id != Guid.Empty && r is null) throw new NotFoundException("Rol");
        r ??= db.Roles.Add(new Role { Name = "" }).Entity;
        r.Name = Required(dto.Name, "Rol adı");
        r.Permissions.Clear();
        r.Permissions.AddRange(permissions.Select(p => new RolePermission { RoleId = r.Id, Permission = p }));

        await EnsureAdminRemainsAsync(ct);
        await CommitAsync("Role.Saved", r.Id, dto, ct);
        return r.Id;
    }

    /// <summary>Kendini kilitleme koruması: personel yönetebilen en az bir aktif kişi kalmalı.</summary>
    private async Task EnsureAdminRemainsAsync(CancellationToken ct)
    {
        var users = db.ChangeTracker.Entries<User>().Select(e => e.Entity).ToList();
        var roles = db.ChangeTracker.Entries<Role>().Select(e => e.Entity).ToDictionary(r => r.Id);
        var dbUsers = await db.Users.AsNoTracking().Where(u => u.IsActive).ToListAsync(ct);
        var dbAdminRoles = await db.Roles.AsNoTracking().Where(r => r.Permissions.Any(p => p.Permission == Permission.ManageUsers))
            .Select(r => r.Id).ToListAsync(ct);

        bool RoleIsAdmin(Guid roleId) => roles.TryGetValue(roleId, out var r)
            ? r.Permissions.Any(p => p.Permission == Permission.ManageUsers)
            : dbAdminRoles.Contains(roleId);

        var effective = dbUsers.Where(u => users.All(x => x.Id != u.Id)).Concat(users.Where(u => u.IsActive));
        if (!effective.Any(u => RoleIsAdmin(u.RoleId)))
            throw new BusinessException("Bu değişiklikten sonra personel yönetebilen kimse kalmıyor. En az bir yönetici aktif olmalı.");
    }

    // ── Yazıcılar, hazırlama yerleri, cihazlar ────────────────────

    public async Task<List<AdminPrinter>> PrintersAsync(CancellationToken ct) =>
        await db.Printers.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(p => p.Name)
            .Select(p => new AdminPrinter(p.Id, p.Name, (PrinterConnectionDto)p.Connection, p.Address, p.Port, p.PaperWidthMm, p.FallbackPrinterId, p.IsActive))
            .ToListAsync(ct);

    public async Task<Guid> SavePrinterAsync(AdminPrinter dto, CancellationToken ct)
    {
        if (dto.PaperWidthMm is not (58 or 80)) throw new BusinessException("Kağıt genişliği 58 veya 80 mm olmalı.");
        if (dto.Port is < 1 or > 65535) throw new BusinessException("Port 1-65535 arasında olmalı.");
        var p = await FindAsync<Printer>(dto.Id, ct) ?? db.Printers.Add(new Printer { Name = "", Address = "" }).Entity;
        if (dto.FallbackPrinterId == p.Id) throw new BusinessException("Yazıcı kendisinin yedeği olamaz.");
        p.Name = Required(dto.Name, "Yazıcı adı");
        p.Connection = (PrinterConnection)dto.Connection;
        p.Address = Required(dto.Address, dto.Connection == PrinterConnectionDto.Network ? "IP adresi" : "Windows yazıcı adı");
        p.Port = dto.Port;
        p.PaperWidthMm = dto.PaperWidthMm;
        p.FallbackPrinterId = dto.FallbackPrinterId;
        p.IsActive = dto.IsActive;
        await CommitAsync("Printer.Saved", p.Id, dto, ct);
        return p.Id;
    }

    public async Task<List<AdminStation>> StationsAsync(CancellationToken ct) =>
        await db.PreparationStations.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(s => s.Name)
            .Select(s => new AdminStation(s.Id, s.Name, s.PrinterId, s.IsActive, s.UsesKitchenDisplay)).ToListAsync(ct);

    public async Task<Guid> SaveStationAsync(AdminStation dto, CancellationToken ct)
    {
        var s = await FindAsync<PreparationStation>(dto.Id, ct) ?? db.PreparationStations.Add(new PreparationStation { Name = "" }).Entity;
        s.Name = Required(dto.Name, "Hazırlama yeri adı");
        s.PrinterId = dto.PrinterId;
        s.IsActive = dto.IsActive;
        s.UsesKitchenDisplay = dto.UsesKitchenDisplay;
        await CommitAsync("Station.Saved", s.Id, dto, ct, menu: true);
        return s.Id;
    }

    public async Task<List<AdminTerminal>> TerminalsAsync(CancellationToken ct) =>
        await db.Terminals.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(t => t.Name)
            .Select(t => new AdminTerminal(t.Id, t.Name, (TerminalTypeDto)t.Type, t.ReceiptPrinterId, t.LastSeenAt, t.IsActive, t.ApprovedAt != null)).ToListAsync(ct);

    public async Task SaveTerminalAsync(AdminTerminal dto, CancellationToken ct)
    {
        var t = await FindAsync<Terminal>(dto.Id, ct) ?? throw new NotFoundException("Cihaz");
        t.Name = Required(dto.Name, "Cihaz adı");
        t.Type = (TerminalType)dto.Type;
        t.ReceiptPrinterId = dto.ReceiptPrinterId;
        t.IsActive = dto.IsActive;
        await CommitAsync("Terminal.Saved", t.Id, dto, ct);
    }

    // ── Ödeme tipleri ve fiyat listeleri ─────────────────────────

    public async Task<List<AdminPaymentMethod>> PaymentMethodsAsync(CancellationToken ct) =>
        await db.PaymentMethods.AsNoTracking().Where(x => x.DeletedAt == null).OrderBy(m => m.SortOrder)
            .Select(m => new AdminPaymentMethod(m.Id, m.Name, (PaymentKindDto)m.Kind, m.SortOrder, m.IsActive)).ToListAsync(ct);

    public async Task<Guid> SavePaymentMethodAsync(AdminPaymentMethod dto, CancellationToken ct)
    {
        var m = await FindAsync<PaymentMethod>(dto.Id, ct) ?? db.PaymentMethods.Add(new PaymentMethod { Name = "" }).Entity;
        m.Name = Required(dto.Name, "Ödeme tipi adı");
        m.Kind = (PaymentKind)dto.Kind;
        m.SortOrder = dto.SortOrder;
        m.IsActive = dto.IsActive;
        await CommitAsync("PaymentMethod.Saved", m.Id, dto, ct);
        return m.Id;
    }

    public async Task<List<AdminPriceList>> PriceListsAsync(CancellationToken ct) =>
        await db.PriceLists.AsNoTracking().Where(x => x.DeletedAt == null).OrderByDescending(p => p.IsDefault).ThenBy(p => p.Name)
            .Select(p => new AdminPriceList(p.Id, p.Name, p.IsDefault, p.IsActive, p.ActiveFrom, p.ActiveTo, p.ActiveDays)).ToListAsync(ct);

    public async Task<Guid> SavePriceListAsync(AdminPriceList dto, CancellationToken ct)
    {
        var p = await FindAsync<PriceList>(dto.Id, ct) ?? db.PriceLists.Add(new PriceList { Name = "" }).Entity;
        if (p.IsDefault && !dto.IsDefault) throw new BusinessException("Varsayılan liste kaldırılamaz; başka bir listeyi varsayılan yapın.");
        if (dto.IsDefault && !dto.IsActive) throw new BusinessException("Varsayılan liste pasif olamaz.");
        if (dto.IsDefault && !p.IsDefault)
        {
            // Önce eskisini kaldır (tek varsayılan kuralı veritabanında da var).
            await db.PriceLists.Where(x => x.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, false), ct);
        }
        if ((dto.ActiveFrom is null) != (dto.ActiveTo is null))
            throw new BusinessException("Saatli liste için hem başlangıç hem bitiş saati yazılmalı (ya da ikisi de boş bırakılmalı).");
        if (dto.IsDefault && dto.ActiveFrom is not null)
            throw new BusinessException("Varsayılan liste saatli olamaz. Happy hour için ayrı bir liste açın.");
        if (dto.ActiveDays is < 0 or > 0x7F) throw new BusinessException("Gün seçimi geçersiz.");
        p.Name = Required(dto.Name, "Liste adı");
        p.IsDefault = dto.IsDefault;
        p.IsActive = dto.IsActive;
        p.ActiveFrom = dto.ActiveFrom;
        p.ActiveTo = dto.ActiveTo;
        p.ActiveDays = dto.ActiveFrom is null ? 0 : dto.ActiveDays;
        await CommitAsync("PriceList.Saved", p.Id, dto, ct, menu: true);
        return p.Id;
    }

    // ── Silme ─────────────────────────────────────────────────────
    //
    // Hiç kullanılmamış kayıt tablodan tamamen silinir. Geçmiş adisyon/ödeme/kasa kayıtlarında adı geçiyorsa
    // (veritabanı yabancı anahtar hatası verir) "silindi" işaretlenir: ekranlardan kaybolur, eski raporlarda adı korunur.

    private async Task<string> RemoveAsync<T>(Guid id, string label, CancellationToken ct, bool menu = false, bool tables = false)
        where T : Entity, ISoftDeletable
    {
        var entity = await db.Set<T>().FindAsync([id], ct);
        if (entity is null || entity.DeletedAt is not null) throw new NotFoundException(label);
        var type = typeof(T).Name;

        db.Remove(entity);
        audit.Log($"{type}.Deleted", type, id, new { label });
        string message;
        try
        {
            await db.SaveChangesAsync(ct);
            message = $"{label} silindi.";
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            db.ChangeTracker.Clear();
            var kept = await db.Set<T>().FindAsync([id], ct) ?? throw new NotFoundException(label);
            kept.DeletedAt = DateTimeOffset.UtcNow;
            if (kept is IDeactivatable d) d.IsActive = false;
            audit.Log($"{type}.Deleted", type, id, new { label, KeptForHistory = true });
            await db.SaveChangesAsync(ct);
            message = $"{label} silindi. (Geçmiş adisyonlarda kullanıldığı için eski raporlarda adı görünmeye devam eder.)";
        }
        if (menu) await notifier.MenuChangedAsync();
        if (tables) await notifier.TablesChangedAsync();
        return message;
    }

    public async Task<string> DeleteCategoryAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Categories.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Kategori");
        var products = await db.Products.CountAsync(p => p.CategoryId == id && p.DeletedAt == null, ct);
        if (products > 0) throw new BusinessException($"\"{c.Name}\" kategorisinde {products} ürün var. Önce ürünleri silin veya başka kategoriye taşıyın.");
        if (await db.Categories.AnyAsync(x => x.ParentId == id && x.DeletedAt == null, ct))
            throw new BusinessException($"\"{c.Name}\" kategorisinin alt kategorileri var. Önce onları silin veya taşıyın.");
        return await RemoveAsync<Category>(id, $"\"{c.Name}\" kategorisi", ct, menu: true);
    }

    public async Task<string> DeleteProductAsync(Guid id, CancellationToken ct)
    {
        var name = await db.Products.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Ürün");
        if (await db.CheckItems.AnyAsync(i => i.ProductId == id && i.Check!.Status == CheckStatus.Open && i.Status != CheckItemStatus.Cancelled, ct))
            throw new BusinessException($"\"{name}\" şu an açık bir adisyonda var. Hesap kapandıktan sonra silebilirsiniz.");
        var combos = await db.ComboComponents.Where(c => c.ProductId == id)
            .Join(db.Products.Where(p => p.DeletedAt == null), c => c.ComboProductId, p => p.Id, (c, p) => p.Name).Distinct().ToListAsync(ct);
        if (combos.Count > 0)
            throw new BusinessException($"\"{name}\" şu menü paketlerinde var: {string.Join(", ", combos)}. Önce paketten çıkarın.");
        await db.Modifiers.Where(m => m.LinkedProductId == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.LinkedProductId, (Guid?)null), ct);
        return await RemoveAsync<Product>(id, $"\"{name}\"", ct, menu: true);
    }

    public async Task<string> DeleteModifierGroupAsync(Guid id, CancellationToken ct)
    {
        var name = await db.ModifierGroups.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Seçenek grubu");
        return await RemoveAsync<ModifierGroup>(id, $"\"{name}\" seçenek grubu", ct, menu: true);
    }

    public async Task<string> DeletePriceListAsync(Guid id, CancellationToken ct)
    {
        var p = await db.PriceLists.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Fiyat listesi");
        if (p.IsDefault) throw new BusinessException("Varsayılan fiyat listesi silinemez. Önce başka bir listeyi varsayılan yapın.");
        if (await db.Checks.AnyAsync(c => c.PriceListId == id && c.Status == CheckStatus.Open, ct))
            throw new BusinessException("Bu fiyat listesiyle açılmış açık adisyon var. Hesaplar kapandıktan sonra silebilirsiniz.");
        await db.Areas.Where(a => a.PriceListId == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.PriceListId, (Guid?)null), ct);
        return await RemoveAsync<PriceList>(id, $"\"{p.Name}\" fiyat listesi", ct, menu: true, tables: true);
    }

    public async Task<string> DeleteTableAsync(Guid id, CancellationToken ct)
    {
        var name = await db.Tables.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Masa");
        if (await db.Checks.AnyAsync(c => c.TableId == id && c.Status == CheckStatus.Open, ct))
            throw new BusinessException($"Masa {name} şu an dolu. Hesap kapandıktan sonra silebilirsiniz.");
        return await RemoveAsync<DiningTable>(id, $"Masa {name}", ct, tables: true);
    }

    /// <summary>Salonu masalarıyla birlikte siler.</summary>
    public async Task<string> DeleteAreaAsync(Guid id, CancellationToken ct)
    {
        var area = await db.Areas.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Salon");
        var tables = await db.Tables.Where(t => t.AreaId == id).ToListAsync(ct);
        var tableIds = tables.Select(t => t.Id).ToList();
        var liveCount = tables.Count(t => t.DeletedAt is null);
        if (await db.Checks.AnyAsync(c => c.TableId != null && tableIds.Contains(c.TableId.Value) && c.Status == CheckStatus.Open, ct))
            throw new BusinessException($"\"{area.Name}\" salonunda dolu masa var. Hesaplar kapandıktan sonra silebilirsiniz.");

        var used = await db.Checks.AnyAsync(c => c.TableId != null && tableIds.Contains(c.TableId.Value), ct);
        if (used)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var t in tables.Where(t => t.DeletedAt is null)) { t.IsActive = false; t.DeletedAt = now; }
            area.IsActive = false;
            area.DeletedAt = now;
        }
        else
        {
            db.Tables.RemoveRange(tables);
            db.Areas.Remove(area);
        }
        await CommitAsync("Area.Deleted", id, new { area.Name, Tables = tables.Count, KeptForHistory = used }, ct, tables: true);
        return $"\"{area.Name}\" salonu ve {liveCount} masası silindi.";
    }

    public async Task<string> DeleteUserAsync(Guid id, CancellationToken ct)
    {
        if (id == currentUser.Id) throw new BusinessException("Kendi hesabınızı silemezsiniz.");
        var u = await db.Users.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Personel");
        if (await db.Checks.AnyAsync(c => c.WaiterId == id && c.Status == CheckStatus.Open, ct))
            throw new BusinessException($"{u.FullName} adına açık adisyon var. Önce masaları başka garsona aktarın veya kapatın.");
        if (await db.CashSessions.AnyAsync(s => s.UserId == id && s.ClosedAt == null, ct))
            throw new BusinessException($"{u.FullName} adına açık kasa var. Önce kasayı kapatın.");
        u.IsActive = false; // yönetici kalıyor mu kontrolü için
        await EnsureAdminRemainsAsync(ct);
        var name = u.FullName;
        db.ChangeTracker.Clear();
        return await RemoveAsync<User>(id, name, ct);
    }

    public async Task<string> DeleteRoleAsync(Guid id, CancellationToken ct)
    {
        var name = await db.Roles.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Rol");
        var users = await db.Users.CountAsync(u => u.RoleId == id && u.DeletedAt == null, ct);
        if (users > 0) throw new BusinessException($"\"{name}\" rolünde {users} personel var. Önce personelin rolünü değiştirin.");
        return await RemoveAsync<Role>(id, $"\"{name}\" rolü", ct);
    }

    public async Task<string> DeletePrinterAsync(Guid id, CancellationToken ct)
    {
        var name = await db.Printers.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Yazıcı");
        // Bu yazıcıya bağlı yerler boşa çıkar (silinmiş yazıcıya fiş gönderilmesin).
        await db.PreparationStations.Where(s => s.PrinterId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.PrinterId, (Guid?)null), ct);
        await db.Terminals.Where(t => t.ReceiptPrinterId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.ReceiptPrinterId, (Guid?)null), ct);
        await db.Printers.Where(p => p.FallbackPrinterId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.FallbackPrinterId, (Guid?)null), ct);
        return await RemoveAsync<Printer>(id, $"\"{name}\" yazıcısı", ct);
    }

    public async Task<string> DeleteStationAsync(Guid id, CancellationToken ct)
    {
        var name = await db.PreparationStations.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Hazırlama yeri");
        // Kategoriler ve ürünler artık bu yere yönlenmesin.
        await db.Categories.Where(c => c.PreparationStationId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.PreparationStationId, (Guid?)null), ct);
        await db.Products.Where(p => p.PreparationStationId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.PreparationStationId, (Guid?)null), ct);
        return await RemoveAsync<PreparationStation>(id, $"\"{name}\" hazırlama yeri", ct, menu: true);
    }

    public async Task<string> DeleteTerminalAsync(Guid id, CancellationToken ct)
    {
        if (id == currentUser.TerminalId) throw new BusinessException("Şu an kullandığınız cihazı silemezsiniz.");
        var name = await db.Terminals.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Cihaz");
        if (await db.CashSessions.AnyAsync(s => s.TerminalId == id && s.ClosedAt == null, ct))
            throw new BusinessException($"{name} cihazında açık kasa var. Önce kasayı kapatın.");
        return await RemoveAsync<Terminal>(id, $"{name} cihazı", ct);
    }

    // ── Müşteriler (paket servis) ────────────────────────────────

    public async Task<List<AdminCustomer>> CustomersAsync(string? query, CancellationToken ct)
    {
        var customers = db.Customers.AsNoTracking().Where(c => c.DeletedAt == null);
        var q = (query ?? "").Trim();
        if (q.Length > 0)
        {
            var phone = Mapping.PhoneSearchKey(q);
            customers = customers.Where(c => EF.Functions.ILike(c.Name, "%" + q + "%")
                || (c.Address != null && EF.Functions.ILike(c.Address, "%" + q + "%"))
                || (phone.Length >= 3 && c.Phone.Contains(phone)));
        }
        var list = await customers.OrderByDescending(c => c.LastOrderAt).ThenBy(c => c.Name).Take(1000)
            .Select(c => new AdminCustomer(c.Id, c.Name, c.Phone, c.Address, c.Directions, c.Note,
                db.Checks.Count(k => k.CustomerId == c.Id && k.Status == CheckStatus.Paid),
                db.Checks.Where(k => k.CustomerId == c.Id && k.Status == CheckStatus.Paid).Sum(k => (decimal?)k.Total) ?? 0,
                c.LastOrderAt, c.AccountBalance, c.CreditLimit, c.LoyaltyPoints, c.ConsentAt))
            .ToListAsync(ct);
        return list;
    }

    public async Task<Guid> SaveCustomerAsync(AdminCustomer dto, CancellationToken ct)
    {
        var phone = Mapping.NormalizePhone(dto.Phone);
        if (phone.Length is < 7 or > 15) throw new BusinessException("Telefon numarası geçersiz.");
        if (await db.Customers.AnyAsync(c => c.Phone == phone && c.DeletedAt == null && c.Id != dto.Id, ct))
            throw new BusinessException($"{Mapping.FormatPhone(phone)} numarası başka bir müşteride kayıtlı.");
        var c = await FindAsync<Customer>(dto.Id, ct) ?? db.Customers.Add(new Customer { Name = "", Phone = "" }).Entity;
        c.Name = Required(dto.Name, "Müşteri adı");
        c.Phone = phone;
        c.Address = string.IsNullOrWhiteSpace(dto.Address) ? null : dto.Address.Trim();
        c.Directions = string.IsNullOrWhiteSpace(dto.Directions) ? null : dto.Directions.Trim();
        c.Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim();
        c.ConsentAt = dto.ConsentAt is null ? null : c.ConsentAt ?? DateTimeOffset.UtcNow;
        await CommitAsync("Customer.Saved", c.Id, new { c.Name, c.Phone }, ct);
        return c.Id;
    }

    /// <summary>
    /// KVKK "verilerimi silin" talebi: müşterinin adı, telefonu ve adresi kartından, geçmiş siparişlerinden,
    /// rezervasyonlarından ve arama kayıtlarından silinir. Tutarlar raporlarda kalır (kişiyle bağı kalmaz).
    /// </summary>
    public async Task<string> ForgetCustomerAsync(Guid id, ForgetCustomerRequest r, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(r.Reason)) throw new BusinessException("Silme sebebi yazılmalı (örn. \"Müşteri talebi\").");
        var c = await db.Customers.FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Müşteri");
        if (await db.Checks.AnyAsync(k => k.CustomerId == id && k.Status == CheckStatus.Open, ct))
            throw new BusinessException("Müşterinin açık siparişi var. Sipariş kapandıktan sonra silin.");
        if (c.AccountBalance != 0) throw new BusinessException($"Müşterinin {c.AccountBalance:N2} ₺ cari bakiyesi var. Önce hesabı kapatın.");

        var phone = c.Phone;
        const string anonymous = "Silinmiş müşteri";
        await db.Checks.Where(k => k.CustomerId == id || k.CustomerPhone == phone).ExecuteUpdateAsync(s => s
            .SetProperty(k => k.CustomerName, anonymous).SetProperty(k => k.CustomerPhone, (string?)null)
            .SetProperty(k => k.DeliveryAddress, (string?)null).SetProperty(k => k.DeliveryDirections, (string?)null), ct);
        await db.Reservations.Where(x => x.CustomerId == id || x.Phone == phone).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CustomerName, anonymous).SetProperty(x => x.Phone, (string?)null).SetProperty(x => x.Note, (string?)null), ct);
        await db.CallLogs.Where(x => x.CustomerId == id || x.Phone == phone).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Phone, (string?)null).SetProperty(x => x.CustomerId, (Guid?)null), ct);
        // İşlem kaydı ayrıntılarında geçen telefon / ad da silinir (kayıt kendisi, yani "ne yapıldı" kalır).
        var namePattern = "%" + c.Name.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        var phonePattern = "%" + phone + "%";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $$"""
            UPDATE audit_logs SET details_json = '{"kvkk": "silindi"}'::jsonb
            WHERE entity_type IN ('Check', 'Customer', 'CallLog', 'Reservation')
              AND (details_json::text LIKE {{phonePattern}} OR (length({{c.Name}}) >= 3 AND details_json::text LIKE {{namePattern}}))
            """, ct);

        c.Name = anonymous;
        c.Phone = "x" + c.Id.ToString("N")[..12]; // benzersiz, numara değil
        c.Address = null;
        c.Directions = null;
        c.Note = null;
        c.ConsentAt = null;
        c.LoyaltyPoints = 0;
        c.DeletedAt = DateTimeOffset.UtcNow;
        // Kişisel veri işlem kaydına yazılmaz; sadece silindiği bilgisi.
        await CommitAsync("Customer.Forgotten", c.Id, new { Reason = r.Reason.Trim() }, ct);
        return "Müşterinin kişisel bilgileri silindi. Satış tutarları raporlarda isimsiz olarak kalır.";
    }

    public async Task<string> DeleteCustomerAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt == null, ct) ?? throw new NotFoundException("Müşteri");
        if (await db.Checks.AnyAsync(k => k.CustomerId == id && k.Status == CheckStatus.Open, ct))
            throw new BusinessException($"{c.Name} adına açık bir sipariş var. Sipariş kapandıktan sonra silebilirsiniz.");
        return await RemoveAsync<Customer>(id, c.Name, ct);
    }

    public async Task<string> DeletePaymentMethodAsync(Guid id, CancellationToken ct)
    {
        var name = await db.PaymentMethods.Where(x => x.Id == id && x.DeletedAt == null).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Ödeme tipi");
        if (!await db.PaymentMethods.AnyAsync(m => m.Id != id && m.IsActive && m.DeletedAt == null, ct))
            throw new BusinessException("En az bir ödeme tipi kalmalı.");
        return await RemoveAsync<PaymentMethod>(id, $"\"{name}\" ödeme tipi", ct);
    }

    // ── Yazdırılamayan fişler ─────────────────────────────────────

    public async Task<List<(Guid Id, string Station, int CheckNo, DateTimeOffset CreatedAt, string? Error)>> FailedTicketsAsync(CancellationToken ct) =>
        (await db.KitchenTickets.AsNoTracking().Where(t => t.PrintStatus == PrintStatus.Failed)
            .OrderByDescending(t => t.CreatedAt).Take(100)
            .Select(t => new { t.Id, Station = t.Station!.Name, t.Check!.CheckNo, t.CreatedAt, t.LastError }).ToListAsync(ct))
        .Select(t => (t.Id, t.Station, t.CheckNo, t.CreatedAt, t.LastError)).ToList();

    public async Task ReprintTicketAsync(Guid ticketId, CancellationToken ct)
    {
        var t = await db.KitchenTickets.FindAsync([ticketId], ct) ?? throw new NotFoundException("Fiş");
        t.PrintStatus = PrintStatus.Queued;
        t.PrintAttempts = Math.Max(1, Math.Min(t.PrintAttempts, 1)); // fişte "(TEKRAR)" yazsın
        t.PrintedAt = null;
        await CommitAsync("Ticket.Reprint", t.Id, new { }, ct);
    }

    public async Task DismissTicketAsync(Guid ticketId, CancellationToken ct)
    {
        var t = await db.KitchenTickets.FindAsync([ticketId], ct) ?? throw new NotFoundException("Fiş");
        t.PrintStatus = PrintStatus.Printed; // elle teslim edildi kabul
        t.LastError = "Elle kapatıldı";
        await CommitAsync("Ticket.Dismissed", t.Id, new { }, ct);
    }
}
