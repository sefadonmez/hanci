using System.Globalization;
using Hanci.Contracts;
using Hanci.Domain;
using Hanci.Domain.Entities;
using Hanci.Infrastructure.Data;
using Hanci.Server.Infrastructure;
using Hanci.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace Hanci.Server.Printing;

/// <summary>Fiş tasarımları: mutfak/bar fişi, hesap (bilgi) fişi, gün sonu raporu, test sayfası.</summary>
public sealed class ReceiptPrinter(HanciDbContext db, SettingsService settings, PrinterTransport transport)
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private static string Money(decimal v) => v.ToString("N2", Tr);
    private static string Qty(decimal v) => v.ToString("0.###", Tr);
    private static string Local(DateTimeOffset t) => t.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Tr);

    private async Task<EscPos> NewDocAsync(Printer printer, CancellationToken ct)
    {
        var table = int.TryParse(await settings.GetAsync(SettingKeys.PrinterCodeTable, ct), out var t) ? t : 13;
        return new EscPos(printer.PaperWidthMm, table);
    }

    // ── Mutfak / bar fişi ─────────────────────────────────────────

    public async Task<byte[]> RenderTicketAsync(KitchenTicket ticket, Printer printer, CancellationToken ct)
    {
        var doc = await NewDocAsync(printer, ct);
        var check = ticket.Check!;
        var place = check.Table is { } table ? $"{table.Area?.Name} / {table.Name}" : check.OrderType switch
        {
            OrderType.TakeAway => "GEL-AL",
            OrderType.Delivery => "PAKET SERVİS",
            _ => "-",
        };

        doc.Center();
        if (ticket.Type == TicketType.Cancel) doc.Size(TextSize.Large).Bold().Line("*** İPTAL ***").Bold(false);
        doc.Size(TextSize.Large).Line(ticket.Station?.Name.ToUpper(Tr) ?? "");
        doc.Size(TextSize.Tall).Bold().Wrapped(place).Bold(false).Size(TextSize.Normal);
        if (check.Table is null && check.CustomerName is { } customer) doc.Bold().Wrapped(customer).Bold(false);
        doc.Left().Separator();
        doc.Columns($"Adisyon #{check.CheckNo}", ticket.CreatedBy?.FullName ?? "");
        doc.Columns(Local(ticket.CreatedAt), ticket.PrintAttempts > 0 ? "(TEKRAR)" : "");
        doc.Separator();

        foreach (var line in ticket.Lines)
        {
            var parts = line.Text.Split('\n');
            doc.Size(TextSize.Tall).Bold().Wrapped($"{Qty(line.Quantity)} x {parts[0]}").Bold(false);
            doc.Size(TextSize.Normal);
            foreach (var extra in parts.Skip(1)) doc.Wrapped(extra, indent: "    ");
        }
        doc.Separator();
        if (check.Note is { } note) doc.Bold().Wrapped($"MASA NOTU: {note}").Bold(false);
        return doc.Cut().ToArray();
    }

    // ── Hesap fişi (bilgi fişi) ───────────────────────────────────

    public async Task PrintBillAsync(Check check, Guid terminalId, CancellationToken ct)
    {
        var printer = await ReceiptPrinterForAsync(terminalId, ct);
        var all = await settings.GetAllAsync(ct);
        var doc = await NewDocAsync(printer, ct);

        doc.Center().Size(TextSize.Large).Bold().Wrapped(all[SettingKeys.RestaurantName], TextSize.Large).Bold(false).Size(TextSize.Normal);
        if (all[SettingKeys.ReceiptHeader] is { Length: > 0 } header) doc.Wrapped(header);
        doc.Line().Bold().Line("HESAP FİŞİ").Bold(false);
        doc.Left().Separator();
        var place = check.Table is { } t ? $"Masa: {t.Name}" : check.OrderType == OrderType.Delivery ? "PAKET SERVİS" : "GEL-AL";
        doc.Columns(place, $"#{check.CheckNo}");
        doc.Columns($"Garson: {check.Waiter?.FullName}", check.Table is null ? "" : $"{check.GuestCount} kişi");
        doc.Line(Local(DateTimeOffset.UtcNow));
        doc.Separator();
        CustomerBlock(doc, check);

        // Aynı ürün + porsiyon + seçenek + durum tek satırda toplanır.
        var lines = check.Items.Where(i => i.Status != CheckItemStatus.Cancelled)
            .GroupBy(i => (i.DisplayName(), i.UnitPrice + i.ModifiersTotal, i.IsComplimentary,
                           string.Join(", ", i.Modifiers.Select(m => m.Name).Order())))
            .Select(g => (Name: g.Key.Item1, Mods: g.Key.Item4, Free: g.Key.IsComplimentary,
                          Qty: g.Sum(i => i.Quantity), Total: g.Sum(i => i.LineTotal)));

        foreach (var l in lines)
        {
            doc.Columns($"{Qty(l.Qty)} x {l.Name}", l.Free ? "İKRAM" : Money(l.Total));
            if (l.Mods.Length > 0) doc.Wrapped($"   + {l.Mods}", indent: "     ");
        }

        doc.Separator();
        if (check.DiscountTotal > 0 || check.ServiceChargeTotal > 0 || check.CoverChargeTotal > 0)
        {
            doc.Columns("Ara Toplam", Money(check.Subtotal));
            if (check.DiscountTotal > 0) doc.Columns("İndirim", "-" + Money(check.DiscountTotal));
            if (check.ServiceChargeTotal > 0) doc.Columns("Servis", Money(check.ServiceChargeTotal));
            if (check.CoverChargeTotal > 0) doc.Columns("Kuver", Money(check.CoverChargeTotal));
        }
        doc.Size(TextSize.Large).Bold().Columns("TOPLAM", Money(check.Total), TextSize.Large).Bold(false).Size(TextSize.Normal);

        var payments = check.Payments.Where(p => p.Status == PaymentStatus.Valid).ToList();
        if (payments.Count > 0)
        {
            doc.Separator();
            foreach (var p in payments) doc.Columns(p.PaymentMethod?.Name ?? "Ödeme", Money(p.Amount));
            var remaining = Math.Max(0, check.Total - check.PaidTotal);
            if (remaining > 0) doc.Bold().Columns("KALAN", Money(remaining)).Bold(false);
        }

        if (check.OrderType == OrderType.Delivery && check.Status == CheckStatus.Open)
        {
            var due = Math.Max(0, check.Total - check.PaidTotal);
            doc.Separator().Bold();
            doc.Wrapped($"ÖDEME: {check.PlannedPaymentMethod?.Name ?? "belirtilmedi"}");
            if (check.ChangeFor is { } changeFor && changeFor > due)
                doc.Wrapped($"{Money(changeFor)} TL'den para üstü: {Money(changeFor - due)} TL");
            doc.Bold(false);
        }

        doc.Separator().Center();
        if (all[SettingKeys.ReceiptFooter] is { Length: > 0 } footer) doc.Wrapped(footer);
        doc.Line("Bilgi fişidir, mali değeri yoktur.");
        await transport.SendAsync(printer, doc.Cut().ToArray(), ct);
    }

    /// <summary>Paket / gel-al: müşteri adı, telefon, adres (kurye bu fişle gider).</summary>
    private static void CustomerBlock(EscPos doc, Check check)
    {
        if (check.Table is not null || (check.CustomerName ?? check.CustomerPhone ?? check.DeliveryAddress) is null) return;
        if (check.CustomerName is { } name) doc.Size(TextSize.Tall).Bold().Wrapped(name).Bold(false).Size(TextSize.Normal);
        if (check.CustomerPhone is { } phone) doc.Bold().Line("Tel: " + Mapping.FormatPhone(phone)).Bold(false);
        if (check.DeliveryAddress is { } address) doc.Wrapped("Adres: " + address);
        if (check.DeliveryDirections is { } directions) doc.Wrapped("Tarif: " + directions);
        doc.Separator();
    }

    // ── Gün sonu raporu ──────────────────────────────────────────

    public async Task PrintDayReportAsync(DayReportDto r, Guid terminalId, CancellationToken ct)
    {
        var printer = await ReceiptPrinterForAsync(terminalId, ct);
        var doc = await NewDocAsync(printer, ct);
        doc.Center().Size(TextSize.Large).Bold().Line("GÜN SONU").Bold(false).Size(TextSize.Normal);
        doc.Line(await settings.GetAsync(SettingKeys.RestaurantName, ct));
        doc.Line($"{r.Date:dd.MM.yyyy}  ({Local(r.OpenedAt)} - {(r.ClosedAt is { } c ? Local(c) : "açık")})");
        doc.Left().Separator();
        doc.Columns("Adisyon sayısı", r.CheckCount.ToString(Tr));
        doc.Columns("Kişi sayısı", r.GuestCount.ToString(Tr));
        doc.Columns("Brüt satış", Money(r.GrossSales));
        doc.Columns("İndirim", "-" + Money(r.DiscountTotal));
        doc.Columns("Servis", Money(r.ServiceChargeTotal));
        doc.Columns("Kuver", Money(r.CoverChargeTotal));
        doc.Bold().Columns("NET SATIŞ", Money(r.NetSales)).Bold(false);
        doc.Columns("Ortalama hesap", Money(r.AverageCheck));

        Section(doc, "ÖDEMELER", r.PaymentsByMethod, withQty: false);
        Section(doc, "KATEGORİLER", r.SalesByCategory, withQty: true);
        Section(doc, "GARSONLAR", r.SalesByWaiter, withQty: false);
        Section(doc, "KDV (dahil)", r.VatBreakdown, withQty: false);

        doc.Separator();
        doc.Columns($"İkram ({r.ComplimentaryCount} adet)", Money(r.ComplimentaryTotal));
        doc.Columns($"İptal ({r.CancelledCount} adet)", Money(r.CancelledTotal));

        Section(doc, "BAHŞİŞLER (garsona)", r.TipsByWaiter ?? [], withQty: false);
        if (r.AccountSales != 0 || r.AccountCollections != 0 || r.PointsEarned != 0 || r.PointsSpent != 0)
        {
            doc.Separator().Bold().Line("VERESİYE / PUAN").Bold(false);
            doc.Columns("Veresiyeye yazılan", Money(r.AccountSales));
            doc.Columns("Veresiye tahsilatı", Money(r.AccountCollections));
            doc.Columns("Kazanılan puan", r.PointsEarned.ToString("N2", Tr));
            doc.Columns("Harcanan puan", r.PointsSpent.ToString("N2", Tr));
        }
        if (r.CashMovements is { Count: > 0 } moves)
        {
            doc.Separator().Bold().Line("KASA GİRİŞ / ÇIKIŞ").Bold(false);
            foreach (var m in moves)
                doc.Columns($"{m.CreatedAt.ToLocalTime().ToString("HH:mm", Tr)} {(m.Type == CashMovementTypeDto.In ? "+" : "-")} {m.Reason}", Money(m.Amount));
        }

        foreach (var s in r.CashSessions)
        {
            doc.Separator().Bold().Line($"KASA: {s.UserName}").Bold(false);
            doc.Columns("Açılış", Money(s.OpeningAmount));
            doc.Columns("Nakit satış", Money(s.CashSales));
            doc.Columns("Kasaya giriş", Money(s.CashIn));
            doc.Columns("Kasadan çıkış", "-" + Money(s.CashOut));
            if (s.CashCollections != 0) doc.Columns("Veresiye tahsilatı", Money(s.CashCollections));
            if (s.CashTips != 0) doc.Columns("Nakit bahşiş", Money(s.CashTips));
            doc.Columns("Olması gereken", Money(s.ExpectedCash));
            if (s.CountedCash is { } counted) doc.Columns("Sayılan", Money(counted));
            if (s.Difference is { } diff) doc.Bold().Columns("FARK", Money(diff)).Bold(false);
        }
        doc.Separator().Center().Line("Bilgi amaçlıdır, mali değeri yoktur.");
        await transport.SendAsync(printer, doc.Cut().ToArray(), ct);
    }

    private static void Section(EscPos doc, string title, IReadOnlyList<AmountLine> lines, bool withQty)
    {
        if (lines.Count == 0) return;
        doc.Separator().Bold().Line(title).Bold(false);
        foreach (var l in lines) doc.Columns(withQty ? $"{l.Name} ({Qty(l.Quantity)})" : l.Name, Money(l.Amount));
    }

    // ── Test sayfası ─────────────────────────────────────────────

    public async Task PrintTestAsync(Guid printerId, CancellationToken ct)
    {
        var printer = await db.Printers.AsNoTracking().FirstOrDefaultAsync(p => p.Id == printerId, ct) ?? throw new NotFoundException("Yazıcı");
        var doc = await NewDocAsync(printer, ct);
        doc.Center().Size(TextSize.Large).Bold().Line("HANCI").Bold(false).Size(TextSize.Normal);
        doc.Line("Yazıcı testi").Line(printer.Name).Left().Separator();
        doc.Line("Türkçe: ÇçĞğİıÖöŞşÜü");
        doc.Line("Eğer yukarıdaki harfler bozuksa");
        doc.Line("Ayarlar > Yazıcı karakter tablosu");
        doc.Line("değerini değiştirin (13, 12, 61...).");
        doc.Separator().Columns("Sol", "Sağ").Columns("Örnek ürün", "123,45");
        await transport.SendAsync(printer, doc.Cut().ToArray(), ct);
    }

    // ── Para çekmecesi ───────────────────────────────────────────

    /// <summary>Bu cihazın fiş yazıcısına bağlı kasa çekmecesini açar (çekmece yazıcının RJ11 girişine takılıdır).</summary>
    public async Task OpenDrawerAsync(Guid terminalId, CancellationToken ct)
    {
        var printer = await ReceiptPrinterForAsync(terminalId, ct);
        var doc = await NewDocAsync(printer, ct);
        await transport.SendAsync(printer, doc.OpenDrawer().ToArray(), ct);
    }

    private async Task<Printer> ReceiptPrinterForAsync(Guid terminalId, CancellationToken ct)
    {
        var printer = await db.Terminals.AsNoTracking().Where(t => t.Id == terminalId)
            .Select(t => t.ReceiptPrinter).FirstOrDefaultAsync(ct);
        if (printer is { IsActive: true }) return printer;

        // Cihaza atanmamışsa: Ana PC'nin yazıcısı
        printer = await db.Terminals.AsNoTracking().Where(t => t.Type == TerminalType.Main && t.ReceiptPrinter != null)
            .Select(t => t.ReceiptPrinter).FirstOrDefaultAsync(ct);
        return printer is { IsActive: true }
            ? printer
            : throw new BusinessException("Bu cihaza adisyon yazıcısı atanmamış (Yönetim > Cihazlar).");
    }
}
