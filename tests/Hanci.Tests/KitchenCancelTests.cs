using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>Mutfak ekranı: iptal, asıl fişin üzerinde gösterilir; ayrı İPTAL kartı sadece yemek önceden hazırlanmışsa kalır.</summary>
public class KitchenCancelTests
{
    private static readonly Guid Kitchen = Guid.NewGuid(), Bar = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static KdsTicket Ticket(bool cancel, int minute, DateTimeOffset? ready, Guid station, params KdsLine[] lines) =>
        new(Guid.NewGuid(), station, cancel, T0.AddMinutes(minute), ready, lines);

    [Fact]
    public void Kismi_iptal_asil_satirda_gorunur_iptal_karti_gizlenir()
    {
        var family = Guid.NewGuid();
        var original = Ticket(false, 0, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Adana", 2));
        var cancel = Ticket(true, 5, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Adana", 1));
        var (cancelled, hidden) = KitchenCancelMatch.Match([original, cancel]);
        Assert.Equal(1m, cancelled[original.Lines[0].LineId]);
        Assert.Contains(cancel.Id, hidden);
    }

    [Fact]
    public void Yemek_iptalden_once_hazirlandiysa_iptal_karti_kalir()
    {
        var family = Guid.NewGuid();
        var original = Ticket(false, 0, T0.AddMinutes(3), Kitchen, new KdsLine(Guid.NewGuid(), family, "Adana", 1));
        var cancel = Ticket(true, 5, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Adana", 1));
        var (_, hidden) = KitchenCancelMatch.Match([original, cancel]);
        Assert.DoesNotContain(cancel.Id, hidden);
    }

    [Fact]
    public void Iptal_sonrasi_hazir_denirse_kart_gizli_kalir()
    {
        var family = Guid.NewGuid();
        var original = Ticket(false, 0, T0.AddMinutes(8), Kitchen, new KdsLine(Guid.NewGuid(), family, "Adana", 1));
        var cancel = Ticket(true, 5, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Adana", 1));
        Assert.Contains(cancel.Id, KitchenCancelMatch.Match([original, cancel]).HiddenCancelTickets);
    }

    [Fact]
    public void Paket_parcalari_kendi_istasyonundaki_satira_eslenir()
    {
        var combo = Guid.NewGuid();
        var bar = Ticket(false, 0, null, Bar, new KdsLine(Guid.NewGuid(), combo, "Burger [Menü]", 2), new KdsLine(Guid.NewGuid(), combo, "Patates [Menü]", 2));
        var kitchen = Ticket(false, 0, null, Kitchen, new KdsLine(Guid.NewGuid(), combo, "Kola [Menü]", 2));
        var cancelBar = Ticket(true, 5, null, Bar, new KdsLine(Guid.NewGuid(), combo, "Patates [Menü]", 1), new KdsLine(Guid.NewGuid(), combo, "Burger [Menü]", 1));
        var (cancelled, hidden) = KitchenCancelMatch.Match([bar, kitchen, cancelBar]);
        Assert.Equal(1m, cancelled[bar.Lines[0].LineId]);
        Assert.Equal(1m, cancelled[bar.Lines[1].LineId]);
        Assert.False(cancelled.ContainsKey(kitchen.Lines[0].LineId));   // mutfaktaki kola etkilenmez
        Assert.Contains(cancelBar.Id, hidden);
    }

    [Fact]
    public void Eslesmeyen_iptal_karti_gosterilir()
    {
        var cancel = Ticket(true, 5, null, Kitchen, new KdsLine(Guid.NewGuid(), Guid.NewGuid(), "Ayran", 1));
        Assert.Empty(KitchenCancelMatch.Match([cancel]).HiddenCancelTickets);
    }

    [Fact]
    public void Iki_iptal_toplami_satir_adedini_asmaz()
    {
        var family = Guid.NewGuid();
        var original = Ticket(false, 0, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Çorba", 3));
        var c1 = Ticket(true, 2, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Çorba", 2));
        var c2 = Ticket(true, 4, null, Kitchen, new KdsLine(Guid.NewGuid(), family, "Çorba", 2));
        var (cancelled, hidden) = KitchenCancelMatch.Match([original, c1, c2]);
        Assert.Equal(3m, cancelled[original.Lines[0].LineId]);
        Assert.Contains(c1.Id, hidden);
        Assert.DoesNotContain(c2.Id, hidden);   // fazlası eşleşmedi: kart kalır
    }
}
