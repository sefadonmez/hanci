using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Services;

/// <summary>
/// İlk çalıştırmada temel kayıtlar (roller, yönetici, ödeme tipleri, Mutfak/Bar).
/// İsteğe bağlı demo restoran: GitHub'dan indirip deneyen kişi programı hemen dolu görsün.
/// </summary>
public sealed class Seeder(HanciDbContext db, ILogger<Seeder> logger)
{
    public const string DefaultAdminPin = "1234";

    public async Task SeedBaseAsync(CancellationToken ct)
    {
        if (await db.Roles.AnyAsync(ct)) return;
        logger.LogInformation("Boş veritabanı: temel kayıtlar oluşturuluyor.");

        var admin = Role("Yönetici", Enum.GetValues<Permission>());
        var cashier = Role("Kasiyer", Permission.TakeOrder, Permission.TakePayment, Permission.CashInOut, Permission.MoveTable, Permission.ApplyDiscount, Permission.ManageReservations);
        var waiter = Role("Garson", Permission.TakeOrder, Permission.MoveTable);
        db.Roles.AddRange(admin, cashier, waiter);

        db.Users.Add(new User { FullName = "Yönetici", Username = "admin", RoleId = admin.Id, PinHash = SecretHasher.Hash(DefaultAdminPin) });

        db.PriceLists.Add(new PriceList { Name = "Standart", IsDefault = true });

        string[] methods = ["Nakit", "Kredi / Banka Kartı", "Multinet", "Pluxee (Sodexo)", "Edenred (Ticket)", "Setcard", "Metropol"];
        for (var i = 0; i < methods.Length; i++)
        {
            var kind = i switch { 0 => PaymentKind.Cash, 1 => PaymentKind.Card, _ => PaymentKind.MealVoucher };
            db.PaymentMethods.Add(new PaymentMethod { Name = methods[i], Kind = kind, SortOrder = i, IsActive = i < 4 });
        }
        // Sadece müşterisi seçili hesaplarda (paket / gel-al) görünür
        db.PaymentMethods.Add(new PaymentMethod { Name = "Veresiye (Cari)", Kind = PaymentKind.OnAccount, SortOrder = 20 });
        db.PaymentMethods.Add(new PaymentMethod { Name = "Puan", Kind = PaymentKind.Loyalty, SortOrder = 21 });

        db.PreparationStations.AddRange(new PreparationStation { Name = "Mutfak" }, new PreparationStation { Name = "Bar" });
        await db.SaveChangesAsync(ct);
    }

    private static Role Role(string name, params Permission[] permissions)
    {
        var role = new Role { Name = name };
        role.Permissions.AddRange(permissions.Select(p => new RolePermission { RoleId = role.Id, Permission = p }));
        return role;
    }

    public async Task SeedDemoAsync(CancellationToken ct)
    {
        if (await db.Products.AnyAsync(p => p.DeletedAt == null, ct)) throw new BusinessException("Menüde zaten ürün var. Demo sadece boş sisteme yüklenebilir.");

        var kitchen = await db.PreparationStations.FirstOrDefaultAsync(s => s.Name == "Mutfak" && s.DeletedAt == null, ct)
            ?? db.PreparationStations.Add(new PreparationStation { Name = "Mutfak" }).Entity;
        var bar = await db.PreparationStations.FirstOrDefaultAsync(s => s.Name == "Bar" && s.DeletedAt == null, ct)
            ?? db.PreparationStations.Add(new PreparationStation { Name = "Bar" }).Entity;
        var list = await db.PriceLists.FirstAsync(p => p.IsDefault, ct);

        // Salonlar ve masalar
        var salon = new Area { Name = "Salon", SortOrder = 0 };
        var garden = new Area { Name = "Bahçe", SortOrder = 1 };
        db.Areas.AddRange(salon, garden);
        for (var i = 0; i < 12; i++)
            db.Tables.Add(new DiningTable { AreaId = salon.Id, Name = $"{i + 1}", PosX = 20 + i % 4 * 140, PosY = 20 + i / 4 * 140 });
        for (var i = 0; i < 8; i++)
            db.Tables.Add(new DiningTable { AreaId = garden.Id, Name = $"B{i + 1}", Shape = TableShape.Round, PosX = 20 + i % 4 * 140, PosY = 20 + i / 4 * 140 });

        // Seçenek grupları
        var remove = Group("Çıkarılacaklar", 0, 0, ("Soğansız", 0), ("Acısız", 0), ("Domatessiz", 0), ("Maydanozsuz", 0));
        var extras = Group("Ekstralar", 0, 0, ("Ekstra kaşar", 40), ("Ekstra tereyağı", 30), ("Közlenmiş biber", 25));
        var doneness = Group("Pişirme", 1, 1, ("Az pişmiş", 0), ("Orta", 0), ("İyi pişmiş", 0));
        var ice = Group("Servis", 0, 1, ("Buzlu", 0), ("Buzsuz", 0));
        db.ModifierGroups.AddRange(remove, extras, doneness, ice);

        var order = 0;
        Category Cat(string name, string color, PreparationStation? station)
        {
            var c = new Category { Name = name, Color = color, SortOrder = order++, PreparationStationId = station?.Id };
            db.Categories.Add(c);
            return c;
        }

        var soups = Cat("Çorbalar", "#E67E22", kitchen);
        var starters = Cat("Başlangıçlar", "#27AE60", kitchen);
        var grills = Cat("Izgaralar", "#C0392B", kitchen);
        var pide = Cat("Pide & Lahmacun", "#D35400", kitchen);
        var desserts = Cat("Tatlılar", "#8E44AD", kitchen);
        var cold = Cat("Soğuk İçecekler", "#2980B9", bar);
        var hot = Cat("Sıcak İçecekler", "#795548", bar);
        var alcohol = Cat("Alkollü İçecekler", "#34495E", bar);
        var other = Cat("Diğer", "#7F8C8D", null); // su, ekmek: hiçbir yere gitmez

        var sort = 0;
        void P(Category c, string name, decimal vat, ModifierGroup[]? groups, params (string Portion, decimal Mult, decimal Price)[] portions)
        {
            var p = new Product { Name = name, CategoryId = c.Id, VatRate = vat, SortOrder = sort++ };
            var ps = 0;
            foreach (var (portionName, mult, price) in portions)
            {
                var portion = new ProductPortion { ProductId = p.Id, Name = portionName, RecipeMultiplier = mult, SortOrder = ps++ };
                portion.Prices.Add(new ProductPrice { PortionId = portion.Id, PriceListId = list.Id, Price = price });
                p.Portions.Add(portion);
            }
            var gs = 0;
            foreach (var g in groups ?? []) p.ModifierGroups.Add(new ProductModifierGroup { ProductId = p.Id, ModifierGroupId = g.Id, SortOrder = gs++ });
            db.Products.Add(p);
        }

        (string, decimal, decimal) N(decimal price) => ("Normal", 1, price);

        // Fiyatlar örnektir (demo).
        P(soups, "Mercimek Çorbası", 10, null, N(120));
        P(soups, "Ezogelin Çorbası", 10, null, N(120));
        P(soups, "İşkembe Çorbası", 10, null, N(180));
        P(starters, "Humus", 10, null, N(150));
        P(starters, "Haydari", 10, null, N(130));
        P(starters, "Acılı Ezme", 10, null, N(130));
        P(starters, "Çoban Salata", 10, [remove], N(140));
        P(grills, "Adana Kebap", 10, [remove, extras], ("Normal", 1, 450), ("1,5 Porsiyon", 1.5m, 640));
        P(grills, "Urfa Kebap", 10, [remove, extras], ("Normal", 1, 450), ("1,5 Porsiyon", 1.5m, 640));
        P(grills, "Kuzu Şiş", 10, [remove, doneness], N(520));
        P(grills, "Tavuk Şiş", 10, [remove], ("Normal", 1, 340), ("Yarım", 0.5m, 200));
        P(grills, "Izgara Köfte", 10, [remove, extras], ("Normal", 1, 380), ("Yarım", 0.5m, 220));
        P(grills, "Antrikot", 10, [doneness, extras], N(750));
        P(pide, "Kıymalı Pide", 10, [remove, extras], N(260));
        P(pide, "Kaşarlı Pide", 10, [extras], N(240));
        P(pide, "Lahmacun", 10, [remove], N(110));
        P(desserts, "Künefe", 10, null, N(220));
        P(desserts, "Baklava (4 dilim)", 10, null, N(240));
        P(desserts, "Sütlaç", 10, null, N(130));
        P(cold, "Ayran", 10, null, ("Küçük", 1, 45), ("Büyük", 1.5m, 65));
        P(cold, "Kola", 10, [ice], N(70));
        P(cold, "Şalgam", 10, null, N(55));
        P(cold, "Maden Suyu", 10, null, N(40));
        P(hot, "Çay", 10, null, N(25));
        P(hot, "Türk Kahvesi", 10, null, N(90));
        P(alcohol, "Rakı", 20, [ice], ("Tek (35 cl)", 1, 220), ("Duble", 2, 400), ("35'lik Şişe", 10, 1600), ("70'lik Şişe", 20, 2900));
        P(alcohol, "Bira (50 cl)", 20, null, N(180));
        P(alcohol, "Kadeh Şarap", 20, null, N(240));
        P(other, "Su (0,5 L)", 10, null, N(20));

        // Demo personel
        // Rol silinmiş veya kullanıcı adı alınmışsa o demo kişi atlanır.
        var roles = await db.Roles.Where(r => r.DeletedAt == null).ToDictionaryAsync(r => r.Name, ct);
        var taken = await db.Users.Where(u => u.DeletedAt == null).Select(u => u.Username).ToListAsync(ct);
        foreach (var (fullName, username, role, pin) in new[]
        {
            ("Ali Garson", "ali", "Garson", "1111"),
            ("Ayşe Garson", "ayse", "Garson", "2222"),
            ("Mehmet Kasiyer", "mehmet", "Kasiyer", "3333"),
        })
        {
            if (taken.Contains(username) || !roles.TryGetValue(role, out var r)) continue;
            // Giriş sadece PIN ile: PIN başka personelde varsa bu demo personeli eklenmez.
            if ((await PinDirectory.FindAsync(db, pin, null, ct)).Count > 0) continue;
            db.Users.Add(new User { FullName = fullName, Username = username, RoleId = r.Id, PinHash = SecretHasher.Hash(pin) });
        }

        var nameSetting = await db.Settings.FindAsync([SettingKeys.RestaurantName], ct);
        if (nameSetting is null) db.Settings.Add(new Setting { Key = SettingKeys.RestaurantName, Value = "Hancı Demo Lokanta" });

        await db.SaveChangesAsync(ct);
    }

    private static ModifierGroup Group(string name, int min, int max, params (string Name, decimal Price)[] items)
    {
        var g = new ModifierGroup { Name = name, MinSelect = min, MaxSelect = max };
        var i = 0;
        foreach (var (n, p) in items) g.Modifiers.Add(new Modifier { GroupId = g.Id, Name = n, PriceDelta = p, SortOrder = i++ });
        return g;
    }
}
