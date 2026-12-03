using Hanci.Domain.Entities;

namespace Hanci.Domain.Rules;

/// <summary>Restoranın hesap ayarları (settings tablosundan okunur).</summary>
public sealed record PricingSettings(decimal ServiceChargePercent, decimal CoverChargePerGuest)
{
    public static readonly PricingSettings None = new(0, 0);
}

/// <summary>
/// Adisyon tutarlarını hesaplar. Tek doğru kaynak budur: sunucu her değişiklikten sonra çağırır.
/// Sıra: Ara toplam → İndirim → Servis ücreti (indirimli tutar üzerinden) → Kuver → Toplam.
/// Servis ücreti ve kuver sadece masaya serviste uygulanır.
/// </summary>
public static class CheckCalculator
{
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal LineTotal(CheckItem item) =>
        item.Status == CheckItemStatus.Cancelled || item.IsComplimentary
            ? 0
            : Round((item.UnitPrice + item.ModifiersTotal) * item.Quantity);

    public static void Recalculate(Check check, PricingSettings settings)
    {
        foreach (var item in check.Items)
        {
            item.ModifiersTotal = item.Modifiers.Sum(m => m.PriceDelta);
            item.LineTotal = LineTotal(item);
        }

        check.Subtotal = check.Items.Sum(i => i.LineTotal);

        // İndirimler sırayla uygulanır; toplam indirim ara toplamı geçemez.
        decimal remaining = check.Subtotal;
        foreach (var d in check.Discounts.OrderBy(d => d.CreatedAt))
        {
            var amount = d.Type == DiscountType.Percent ? Round(check.Subtotal * d.Value / 100m) : Round(d.Value);
            d.Amount = Math.Min(amount, remaining);
            remaining -= d.Amount;
        }
        check.DiscountTotal = check.Subtotal - remaining;

        var isDineIn = check.OrderType == OrderType.DineIn;
        check.ServiceChargeTotal = isDineIn ? Round(remaining * settings.ServiceChargePercent / 100m) : 0;
        check.CoverChargeTotal = isDineIn && check.Items.Any(i => i.Status != CheckItemStatus.Cancelled)
            ? Round(settings.CoverChargePerGuest * check.GuestCount)
            : 0;

        check.Total = remaining + check.ServiceChargeTotal + check.CoverChargeTotal;
        check.PaidTotal = check.Payments.Where(p => p.Status == PaymentStatus.Valid).Sum(p => p.Amount);
    }

    public static decimal Remaining(Check check) => Math.Max(0, check.Total - check.PaidTotal);

    /// <summary>
    /// Ürün bazlı hesap bölme: seçilen kalemlerin, indirim/servis/kuver oranı korunarak payına düşen tutar.
    /// Örn. 1000 TL'lik hesapta %10 indirim varsa 200 TL'lik kalemlerin payı 180 TL (+ servis).
    /// </summary>
    public static decimal ShareOf(Check check, IEnumerable<(CheckItem Item, decimal Quantity)> selection)
    {
        if (check.Subtotal == 0) return 0;
        var selected = selection.Sum(s => s.Item.Quantity == 0 ? 0 : s.Item.LineTotal * s.Quantity / s.Item.Quantity);
        return Round(check.Total * selected / check.Subtotal);
    }
}
