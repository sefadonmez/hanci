using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;

namespace Hanci.Tests;

public class CheckCalculatorTests
{
    private static CheckItem Item(decimal price, decimal qty = 1, params decimal[] modifierPrices)
    {
        var item = new CheckItem { ProductName = "Ürün", PortionName = "Normal", UnitPrice = price, Quantity = qty };
        foreach (var m in modifierPrices) item.Modifiers.Add(new CheckItemModifier { Name = "Ekstra", PriceDelta = m });
        return item;
    }

    private static Check NewCheck(OrderType type = OrderType.DineIn, int guests = 2, params CheckItem[] items)
    {
        var check = new Check { OrderType = type, GuestCount = guests };
        check.Items.AddRange(items);
        return check;
    }

    [Fact]
    public void Subtotal_includes_quantity_and_modifiers()
    {
        var check = NewCheck(items: [Item(450, 2, 30), Item(100)]);
        CheckCalculator.Recalculate(check, PricingSettings.None);

        Assert.Equal(960 + 100, check.Subtotal);
        Assert.Equal(1060, check.Total);
    }

    [Fact]
    public void Cancelled_and_complimentary_items_are_zero()
    {
        var cancelled = Item(300);
        cancelled.Status = CheckItemStatus.Cancelled;
        var free = Item(200);
        free.IsComplimentary = true;
        var check = NewCheck(items: [Item(100), cancelled, free]);

        CheckCalculator.Recalculate(check, PricingSettings.None);

        Assert.Equal(100, check.Total);
    }

    [Fact]
    public void Service_charge_is_on_discounted_amount_and_cover_per_guest()
    {
        var check = NewCheck(guests: 3, items: [Item(1000)]);
        check.Discounts.Add(new CheckDiscount { Type = DiscountType.Percent, Value = 10 });

        CheckCalculator.Recalculate(check, new PricingSettings(ServiceChargePercent: 10, CoverChargePerGuest: 50));

        Assert.Equal(100, check.DiscountTotal);
        Assert.Equal(90, check.ServiceChargeTotal);   // (1000 - 100) * %10
        Assert.Equal(150, check.CoverChargeTotal);    // 3 kişi * 50
        Assert.Equal(900 + 90 + 150, check.Total);
    }

    [Fact]
    public void Takeaway_has_no_service_or_cover()
    {
        var check = NewCheck(OrderType.TakeAway, items: [Item(500)]);
        CheckCalculator.Recalculate(check, new PricingSettings(10, 50));
        Assert.Equal(500, check.Total);
    }

    [Fact]
    public void Empty_table_has_no_cover_charge()
    {
        var check = NewCheck(guests: 4);
        CheckCalculator.Recalculate(check, new PricingSettings(10, 50));
        Assert.Equal(0, check.Total);
    }

    [Fact]
    public void Discounts_never_exceed_subtotal()
    {
        var check = NewCheck(items: [Item(100)]);
        check.Discounts.Add(new CheckDiscount { Type = DiscountType.Amount, Value = 80, CreatedAt = DateTimeOffset.UtcNow });
        check.Discounts.Add(new CheckDiscount { Type = DiscountType.Amount, Value = 80, CreatedAt = DateTimeOffset.UtcNow.AddSeconds(1) });

        CheckCalculator.Recalculate(check, PricingSettings.None);

        Assert.Equal(100, check.DiscountTotal);
        Assert.Equal(20, check.Discounts[1].Amount);
        Assert.Equal(0, check.Total);
    }

    [Fact]
    public void Paid_total_ignores_voided_payments()
    {
        var check = NewCheck(items: [Item(300)]);
        check.Payments.Add(new Payment { Amount = 100 });
        check.Payments.Add(new Payment { Amount = 200, Status = PaymentStatus.Voided });

        CheckCalculator.Recalculate(check, PricingSettings.None);

        Assert.Equal(100, check.PaidTotal);
        Assert.Equal(200, CheckCalculator.Remaining(check));
    }

    [Fact]
    public void Rounding_is_away_from_zero_to_kurus()
    {
        var check = NewCheck(items: [Item(33.335m)]);
        CheckCalculator.Recalculate(check, PricingSettings.None);
        Assert.Equal(33.34m, check.Total);
    }

    [Fact]
    public void Item_split_share_keeps_discount_and_service_ratio()
    {
        var kebap = Item(800);
        var raki = Item(200);
        var check = NewCheck(guests: 1, items: [kebap, raki]);
        check.Discounts.Add(new CheckDiscount { Type = DiscountType.Percent, Value = 10 });
        CheckCalculator.Recalculate(check, new PricingSettings(10, 0)); // 1000 → 900 + 90 = 990

        var share = CheckCalculator.ShareOf(check, [(raki, 1m)]);

        Assert.Equal(198, share); // 990 * 200 / 1000
    }
}

public class StationRouterTests
{
    private static readonly Guid Kitchen = Guid.NewGuid();
    private static readonly Guid Bar = Guid.NewGuid();
    private static readonly Guid Dessert = Guid.NewGuid();

    [Fact]
    public void Product_override_wins_then_category_then_parent()
    {
        var drinks = new Category { Name = "İçecekler", PreparationStationId = Bar };
        var alcohol = new Category { Name = "Alkollü", ParentId = drinks.Id };
        var food = new Category { Name = "Yemekler", PreparationStationId = Kitchen };
        var categories = new[] { drinks, alcohol, food }.ToDictionary(c => c.Id);

        var raki = new Product { Name = "Rakı", CategoryId = alcohol.Id };
        var kebap = new Product { Name = "Adana", CategoryId = food.Id };
        var kunefe = new Product { Name = "Künefe", CategoryId = food.Id, PreparationStationId = Dessert };

        Assert.Equal(Bar, StationRouter.Resolve(raki, categories));
        Assert.Equal(Kitchen, StationRouter.Resolve(kebap, categories));
        Assert.Equal(Dessert, StationRouter.Resolve(kunefe, categories));
    }

    [Fact]
    public void No_station_and_cyclic_categories_return_null()
    {
        var a = new Category { Name = "A" };
        var b = new Category { Name = "B", ParentId = a.Id };
        a.ParentId = b.Id; // hatalı veri: döngü
        var categories = new[] { a, b }.ToDictionary(c => c.Id);

        Assert.Null(StationRouter.Resolve(new Product { Name = "Su", CategoryId = a.Id }, categories));
    }
}

public class SecretHasherTests
{
    [Fact]
    public void Hash_verifies_and_rejects_wrong_secret()
    {
        var hash = SecretHasher.Hash("1234");
        Assert.True(SecretHasher.Verify("1234", hash));
        Assert.False(SecretHasher.Verify("1235", hash));
        Assert.DoesNotContain("1234", hash);
    }

    [Theory]
    [InlineData("1234", true)]
    [InlineData("123456", true)]
    [InlineData("123", false)]
    [InlineData("1234567", false)]
    [InlineData("12a4", false)]
    public void Pin_rules(string pin, bool valid) => Assert.Equal(valid, SecretHasher.IsValidPin(pin));
}
