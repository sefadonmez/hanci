using Hanci.Contracts;
using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>1.2 özellikleri: saatli fiyat (happy hour), toplu fiyat yuvarlama, içe aktarma ad eşleştirme.</summary>
public class Asama12Tests
{
    private static DateTime At(DayOfWeek day, int hour, int minute = 0)
    {
        // 2026-11-30 Pazartesi
        var monday = new DateTime(2026, 11, 30);
        var offset = day == DayOfWeek.Sunday ? 6 : (int)day - 1;
        return monday.AddDays(offset).AddHours(hour).AddMinutes(minute);
    }

    [Theory]
    [InlineData(16, 59, false)]
    [InlineData(17, 0, true)]
    [InlineData(18, 30, true)]
    [InlineData(19, 0, false)]
    public void Happy_hour_ayni_gun_araligi(int h, int m, bool expected) =>
        Assert.Equal(expected, PriceSchedule.IsActive(new TimeOnly(17, 0), new TimeOnly(19, 0), 0, At(DayOfWeek.Wednesday, h, m)));

    [Fact]
    public void Gece_yarisini_gecen_aralik_onceki_gunun_gunu_sayilir()
    {
        // Sadece Cuma 22:00-02:00
        var friday = 1 << PriceSchedule.DayBit(DayOfWeek.Friday);
        Assert.True(PriceSchedule.IsActive(new TimeOnly(22, 0), new TimeOnly(2, 0), friday, At(DayOfWeek.Friday, 23)));
        Assert.True(PriceSchedule.IsActive(new TimeOnly(22, 0), new TimeOnly(2, 0), friday, At(DayOfWeek.Saturday, 1)));
        Assert.False(PriceSchedule.IsActive(new TimeOnly(22, 0), new TimeOnly(2, 0), friday, At(DayOfWeek.Saturday, 23)));
        Assert.False(PriceSchedule.IsActive(new TimeOnly(22, 0), new TimeOnly(2, 0), friday, At(DayOfWeek.Friday, 1)));
    }

    [Fact]
    public void Gun_secimi_ve_tum_gun()
    {
        var weekend = (1 << PriceSchedule.DayBit(DayOfWeek.Saturday)) | (1 << PriceSchedule.DayBit(DayOfWeek.Sunday));
        Assert.True(PriceSchedule.IsActive(new TimeOnly(0, 0), new TimeOnly(0, 0), weekend, At(DayOfWeek.Sunday, 12)));
        Assert.False(PriceSchedule.IsActive(new TimeOnly(0, 0), new TimeOnly(0, 0), weekend, At(DayOfWeek.Monday, 12)));
        Assert.Equal("Cmt, Paz, tüm gün", PriceSchedule.Describe(new TimeOnly(0, 0), new TimeOnly(0, 0), weekend));
        Assert.Equal("Her gün, 17:00-19:00", PriceSchedule.Describe(new TimeOnly(17, 0), new TimeOnly(19, 0), 0));
    }

    [Fact]
    public void Fiyat_secimi_saatli_liste_once_sonra_adisyon_sonra_varsayilan()
    {
        Guid def = Guid.NewGuid(), garden = Guid.NewGuid(), happy = Guid.NewGuid();
        var schedules = new[] { new PriceScheduleDto(happy, "Happy", new TimeOnly(17, 0), new TimeOnly(19, 0), 0) };
        var inHappy = At(DayOfWeek.Tuesday, 18);
        var outside = At(DayOfWeek.Tuesday, 20);

        var all = new Dictionary<Guid, decimal> { [def] = 100, [garden] = 110, [happy] = 80 };
        Assert.Equal(80, PriceSchedule.PriceOf(all, garden, def, schedules, inHappy));
        Assert.Equal(110, PriceSchedule.PriceOf(all, garden, def, schedules, outside));

        // Saatli listede fiyatı olmayan ürün normal fiyatından satılır
        var noHappy = new Dictionary<Guid, decimal> { [def] = 100 };
        Assert.Equal(100, PriceSchedule.PriceOf(noHappy, garden, def, schedules, inHappy));
        Assert.Null(PriceSchedule.PriceOf(new Dictionary<Guid, decimal>(), garden, def, schedules, inHappy));
    }

    [Theory]
    [InlineData(237, 5, 235)]
    [InlineData(238, 5, 240)]
    [InlineData(237.5, 5, 240)]
    [InlineData(99.994, 0, 99.99)]
    [InlineData(12.3, 0.5, 12.5)]
    public void Fiyat_yuvarlama(decimal price, decimal roundTo, decimal expected) =>
        Assert.Equal(expected, MenuToolsService.RoundPrice(price, roundTo));

    [Fact]
    public void Toplu_fiyat_yuzde_ve_tutar()
    {
        Assert.Equal(110, MenuToolsService.NewPrice(100, BulkPriceModeDto.Percent, 10, 0));
        Assert.Equal(90, MenuToolsService.NewPrice(100, BulkPriceModeDto.Percent, -10, 0));
        Assert.Equal(145, MenuToolsService.NewPrice(130, BulkPriceModeDto.Percent, 12, 5)); // 145,6 → 145
        Assert.Equal(115, MenuToolsService.NewPrice(100, BulkPriceModeDto.Amount, 15, 0));
    }

    [Fact]
    public void Icerik_aktarmada_ad_eslestirme_buyuk_kucuk_ve_bosluk_farki_gozetmez()
    {
        Assert.Equal(MenuToolsService.Key("  ADANA   Kebap "), MenuToolsService.Key("adana kebap"));
        Assert.Equal(MenuToolsService.Key("IZGARA"), MenuToolsService.Key("ızgara")); // Türkçe I → ı
    }
}
