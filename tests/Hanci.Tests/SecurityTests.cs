using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>1.4: güvenlik sertleştirmeleri.</summary>
public class SecurityTests
{
    [Theory]
    [InlineData(@"C:\Program Files\Hanci\pgsql\bin\pg_dump.exe", true)]
    [InlineData(@"D:\pg\PG_DUMP.EXE", true)]
    [InlineData(@"\\kotu-pc\pay\pg_dump.exe", false)]      // ağ paylaşımı: başkasının programı SYSTEM olarak çalışırdı
    [InlineData(@"\\?\C:\x\pg_dump.exe", false)]
    [InlineData(@"C:\Windows\System32\cmd.exe", false)]
    [InlineData(@"pg_dump.exe", false)]                    // göreli yol
    [InlineData(@"C:\a\..\b\pg_dump.exe", false)]
    public void Pg_dump_yolu_sadece_yerel_pg_dump(string path, bool ok) => Assert.Equal(ok, SettingsService.IsSafePgDump(path));

    [Theory]
    [InlineData(@"C:\ProgramData\Hanci\Yedekler", true)]
    [InlineData(@"E:\Hanci", true)]
    [InlineData(@"\\nas\yedek", false)]
    [InlineData(@"//nas/yedek", false)]
    [InlineData(@"Yedekler", false)]
    public void Yedek_klasoru_sadece_yerel(string path, bool ok) => Assert.Equal(ok, SettingsService.IsLocalFolder(path));

    [Fact]
    public void Giris_kilidi_her_seferinde_uzar()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), LoginThrottle.LockDuration(0));
        Assert.Equal(TimeSpan.FromMinutes(2), LoginThrottle.LockDuration(1));
        Assert.Equal(TimeSpan.FromMinutes(32), LoginThrottle.LockDuration(5));
        Assert.Equal(TimeSpan.FromMinutes(60), LoginThrottle.LockDuration(6));
        Assert.Equal(TimeSpan.FromMinutes(60), LoginThrottle.LockDuration(40));
    }

    [Fact]
    public void Kilit_besinci_hatada_baslar_ikincide_uzar()
    {
        var time = new FakeTime();
        var t = new LoginThrottle(time);
        for (var i = 0; i < 4; i++) t.RegisterFailure("ip:x");
        Assert.False(t.IsLocked("ip:x"));
        t.RegisterFailure("ip:x");
        Assert.True(t.IsLocked("ip:x"));
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(t.IsLocked("ip:x"));
        for (var i = 0; i < 5; i++) t.RegisterFailure("ip:x");
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(t.IsLocked("ip:x"));      // ikinci kilit 2 dakika
        t.Reset("ip:x");
        Assert.False(t.IsLocked("ip:x"));
    }

    [Fact]
    public void Cihaz_anahtari_rastgele_ve_ozeti_sabit()
    {
        var a = DeviceGate.NewKey();
        Assert.NotEqual(a, DeviceGate.NewKey());
        Assert.True(a.Length >= 40);
        Assert.Equal(DeviceGate.Hash(a), DeviceGate.Hash(a));
        Assert.Equal(64, DeviceGate.Hash(a).Length);
    }

    [Theory]
    [InlineData("{}", false, false)]
    [InlineData("", false, false)]
    [InlineData("""{"TCP":{"443":{"HTTPS":true}},"Web":{"x:443":{}}}""", true, false)]
    [InlineData("""{"TCP":{"443":{"HTTPS":true}},"AllowFunnel":{"x.ts.net:443":true}}""", true, true)]
    [InlineData("""{"AllowFunnel":{"x.ts.net:443":false}}""", true, false)]
    public void Tailscale_serve_funnel_okunur(string json, bool serve, bool funnel) =>
        Assert.Equal((serve, funnel), TailscaleCli.ParseServe(json));

    [Theory]
    [InlineData(0x041000u, "açık", true, false)]
    [InlineData(0x040000u, "kapalı", false, false)]
    [InlineData(0x042000u, "askıya alınmış", false, false)]
    [InlineData(0x041010u, "açık", true, true)]
    [InlineData(0x060100u, "kapalı", false, false)]
    public void Antivirus_durumu_cozulur(uint state, string text, bool on, bool outdated) =>
        Assert.Equal((text, on, outdated), SecurityCheckService.DecodeAvState(state));

    private sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
