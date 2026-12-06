using Hanci.Contracts;
using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>1.4: Telegram gün sonu mesajı.</summary>
public class TelegramTests
{
    private static DayReportDto Report(int cancelled = 0, decimal diff = 0) => new(Guid.NewGuid(), new DateOnly(2026, 12, 6),
        DateTimeOffset.UtcNow, new DateTimeOffset(2026, 12, 6, 20, 15, 0, TimeSpan.Zero), 12, 30, 5200, 200, 0, 0, 5000, 416.67m,
        [new AmountLine("Nakit", 5, 2000), new AmountLine("Kart", 7, 3000)], [],
        [new AmountLine("Adana", 10, 2800), new AmountLine("Ayran", 20, 600)], [], [],
        0, 0, cancelled * 100, cancelled,
        [new SessionSummaryDto(Guid.NewGuid(), "Ayşe", 500, 2000, 0, 0, 2500, 2500 + diff, diff, [])],
        CashMovements: [new CashMovementDto(Guid.NewGuid(), CashMovementTypeDto.Out, 150, "Ekmek", "Ayşe", DateTimeOffset.UtcNow, null)]);

    [Fact]
    public void Ozet_satis_ve_odemeleri_icerir()
    {
        var text = TelegramReport.DayEnd("Lokanta", Report());
        Assert.Contains("Lokanta · Gün sonu", text);
        Assert.Contains("Satış: 5.000,00 ₺", text);
        Assert.Contains("• Kart: 3.000,00 ₺", text);
        Assert.Contains("Adana × 10", text);
        Assert.Contains("Kasadan çıkış: 1 kayıt, 150,00 ₺", text);
        Assert.Contains("İndirim: 200,00 ₺", text);
        Assert.True(text.Length < 4096); // Telegram mesaj sınırı
    }

    [Fact]
    public void Iptal_ve_kasa_farki_dikkat_bolumunde()
    {
        var text = TelegramReport.DayEnd("L", Report(cancelled: 3, diff: -50));
        Assert.Contains("İptal: 3 ürün, 300,00 ₺", text);
        Assert.Contains("Kasa farkı (Ayşe): -50,00 ₺", text);
    }
}
