using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Domain.Rules;

namespace Hanci.Server.Services;

public static class Mapping
{
    public static CheckDto ToDto(this Check c, IReadOnlyDictionary<Guid, decimal>? paidQuantities = null) => new(
        c.Id, c.CheckNo, (OrderTypeDto)c.OrderType, c.TableId, c.Table?.Name,
        c.GuestCount, c.Waiter?.FullName ?? "", (CheckStatusDto)c.Status, c.Note,
        c.OpenedAt, c.BillPrintedAt, c.PriceListId,
        c.Subtotal, c.DiscountTotal, c.ServiceChargeTotal, c.CoverChargeTotal,
        c.Total, c.PaidTotal, CheckCalculator.Remaining(c), c.RowVersion,
        c.Items.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id).Select(i => new CheckItemDto(
            i.Id, i.ProductId, i.ProductName, i.PortionName, i.Quantity, i.UnitPrice, i.ModifiersTotal, i.LineTotal,
            (CheckItemStatusDto)i.Status, i.IsComplimentary, i.Note,
            i.Modifiers.Select(m => m.Name).ToList(),
            paidQuantities?.GetValueOrDefault(i.Id) ?? 0, i.CreatedAt, i.Reason)).ToList(),
        c.Discounts.OrderBy(d => d.CreatedAt).Select(d => new DiscountDto(d.Id, (DiscountTypeDto)d.Type, d.Value, d.Amount, d.Reason)).ToList(),
        c.Payments.OrderBy(p => p.CreatedAt).Select(p => new PaymentDto(
            p.Id, p.PaymentMethod?.Name ?? "", p.Amount, p.ChangeAmount, p.Status == PaymentStatus.Voided, p.CreatedAt,
            p.TipAmount, (PaymentKindDto)(p.PaymentMethod?.Kind ?? PaymentKind.Other))).ToList(),
        c.OrderType == OrderType.DineIn && c.CustomerName is null && c.CustomerId is null ? null : new DeliveryDto(
            c.CustomerId, c.CustomerName, c.CustomerPhone, c.DeliveryAddress, c.DeliveryDirections,
            c.PlannedPaymentMethodId, c.PlannedPaymentMethod?.Name, c.ChangeFor,
            c.DispatchedAt, c.Courier?.FullName, c.Customer?.OrderCount ?? 0,
            c.Customer?.LoyaltyPoints ?? 0, c.Customer?.AccountBalance ?? 0, c.Customer?.CreditLimit ?? 0, c.Customer?.ConsentAt is not null));

    public static CustomerDto ToDto(this Customer c) =>
        new(c.Id, c.Name, c.Phone, c.Address, c.Directions, c.Note, c.OrderCount, c.LastOrderAt);

    /// <summary>Telefonu sadece rakam olarak saklar: "0 (532) 123 45 67" → "5321234567".</summary>
    public static string NormalizePhone(string? phone)
    {
        var digits = new string((phone ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 12 && digits.StartsWith("90")) digits = digits[2..];
        if (digits.Length == 11 && digits.StartsWith('0')) digits = digits[1..];
        return digits;
    }

    /// <summary>Arama için: yazılan numaranın parçası ("0532 12" → "53212"); saklanan numaralarda baştaki 0 yoktur.</summary>
    public static string PhoneSearchKey(string? text)
    {
        var digits = new string((text ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("90") && digits.Length > 10) digits = digits[2..];
        return digits.TrimStart('0');
    }

    /// <summary>Ekranda ve fişte: "0532 123 45 67".</summary>
    public static string FormatPhone(string? phone) => phone is { Length: 10 } p
        ? $"0{p[..3]} {p[3..6]} {p[6..8]} {p[8..]}"
        : phone ?? "";

    /// <summary>Fişte ve ekranda görünen kalem metni: "Adana Kebap (Yarım)".</summary>
    public static string DisplayName(this CheckItem i) =>
        i.PortionName is "Normal" or "" ? i.ProductName : $"{i.ProductName} ({i.PortionName})";
}
