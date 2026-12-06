using System.Security.Cryptography;
using Hanci.Server.Services;

namespace Hanci.Tests;

/// <summary>1.4.1: yedek şifreleme, dış yedek ve geri yükleme yardımcıları.</summary>
public class BackupProtectionTests
{
    private const int FastIterations = 100_000; // testler hızlı olsun (gerçek yedek 600.000 tur)

    private static async Task<byte[]> Encrypt(byte[] data, string password)
    {
        using var output = new MemoryStream();
        await BackupCrypto.EncryptAsync(new MemoryStream(data), output, password, CancellationToken.None, FastIterations);
        return output.ToArray();
    }

    private static async Task<byte[]> Decrypt(byte[] data, string password)
    {
        using var output = new MemoryStream();
        await BackupCrypto.DecryptAsync(new MemoryStream(data), output, password, CancellationToken.None);
        return output.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1 << 20)]            // tam bir parça: sonda boş "son" parça olmalı
    [InlineData((1 << 20) * 2 + 7)]  // birden fazla parça
    public async Task Sifreli_yedek_dogru_parolayla_aynen_acilir(int size)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var enc = await Encrypt(data, "dogru-parola-123");
        Assert.Equal(data, await Decrypt(enc, "dogru-parola-123"));
        if (size > 64) Assert.False(enc.AsSpan(100).IndexOf(data.AsSpan(0, 32)) >= 0); // düz metin dosyada görünmez
    }

    [Fact]
    public async Task Ayni_veri_her_seferinde_farkli_sifrelenir()
    {
        var data = new byte[1000];
        Assert.NotEqual(await Encrypt(data, "dogru-parola-123"), await Encrypt(data, "dogru-parola-123"));
    }

    [Fact]
    public async Task Yanlis_parola_reddedilir()
    {
        var enc = await Encrypt(RandomNumberGenerator.GetBytes(5000), "dogru-parola-123");
        var ex = await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt(enc, "yanlis-parola-123"));
        Assert.Contains("Parola yanlış", ex.Message);
    }

    [Fact]
    public async Task Kesilmis_degistirilmis_veya_eklenmis_dosya_reddedilir()
    {
        var enc = await Encrypt(RandomNumberGenerator.GetBytes((1 << 20) + 500), "dogru-parola-123");

        // Yarıda kalmış kopya: ilk parça sağlam, son parça yok
        await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt(enc[..((1 << 20) + 37 + 5 + 16)], "dogru-parola-123"));
        await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt(enc[..^1], "dogru-parola-123"));

        // İkinci parçada bir bayt değişmiş
        var tampered = (byte[])enc.Clone();
        tampered[^30] ^= 1;
        var ex = await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt(tampered, "dogru-parola-123"));
        Assert.Contains("değiştirilmiş", ex.Message);

        // Sona veri eklenmiş
        await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt([.. enc, 0], "dogru-parola-123"));

        // "Son parça" işareti ilk parçaya taşınmış (dosyayı kısaltma denemesi)
        var cut = (byte[])enc.Clone();
        cut[37] = 1;
        await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt(cut, "dogru-parola-123"));
    }

    [Fact]
    public async Task Sifresiz_dosya_taninir()
    {
        var dir = Directory.CreateTempSubdirectory("hanci-test-");
        try
        {
            var plain = Path.Combine(dir.FullName, "a.backup");
            var enc = Path.Combine(dir.FullName, "a.hyedek");
            await File.WriteAllBytesAsync(plain, "PGDMP-gibi-bir-sey"u8.ToArray());
            await File.WriteAllBytesAsync(enc, await Encrypt([1, 2, 3], "dogru-parola-123"));
            Assert.False(BackupCrypto.IsEncrypted(plain));
            Assert.True(BackupCrypto.IsEncrypted(enc));
            await Assert.ThrowsAsync<BackupDecryptException>(() => Decrypt(File.ReadAllBytes(plain), "dogru-parola-123"));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("kisa", false)]
    [InlineData("aaaaaaaaaaaa", false)]
    [InlineData(" bosluklu-parola", false)]
    [InlineData("Lokanta2026!", true)]
    public void Yedek_parolasi_kurali(string password, bool ok) => Assert.Equal(ok, BackupCrypto.ValidatePassword(password) is null);

    [Fact]
    public void Yedekteki_veritabani_surumleri_okunur()
    {
        const string output = """
            --
            -- PostgreSQL database dump
            --
            COPY public.__ef_migrations (migration_id, product_version) FROM stdin;
            20261203120000_Ilk	10.0.15
            20261206133448_Asama14	10.0.15
            \.

            """;
        Assert.Equal(["20261203120000_Ilk", "20261206133448_Asama14"], RestoreService.ParseMigrations(output.Replace("\r\n", "\n")));
        Assert.Empty(RestoreService.ParseMigrations("-- boş\n"));
    }

    [Theory]
    [InlineData("/HanciYedek", "/HanciYedek")]
    [InlineData("HanciYedek/", "/HanciYedek")]
    [InlineData(@"\volume1\HanciYedek", "/volume1/HanciYedek")]
    [InlineData("", null)]
    [InlineData("/a/../etc", null)]
    [InlineData("/a;b|c", null)]
    public void Nas_klasoru_duzenlenir(string input, string? expected) => Assert.Equal(expected, OffsiteBackupService.NormalizeRemoteFolder(input));

    [Fact]
    public void Hep_ayni_usb_takiliysa_uyarir()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        OffsiteBackupService.UsbSeenDto Seen(int firstDaysAgo, int lastDaysAgo) => new(now.AddDays(-firstDaysAgo), now.AddDays(-lastDaysAgo));

        Assert.Null(OffsiteBackupService.UsbRotationWarning(new Dictionary<string, OffsiteBackupService.UsbSeenDto>(), now));
        Assert.Null(OffsiteBackupService.UsbRotationWarning(new Dictionary<string, OffsiteBackupService.UsbSeenDto> { ["A"] = Seen(3, 0) }, now));                 // yeni başladı
        Assert.NotNull(OffsiteBackupService.UsbRotationWarning(new Dictionary<string, OffsiteBackupService.UsbSeenDto> { ["A"] = Seen(20, 0) }, now));             // 20 gündür tek disk
        Assert.Null(OffsiteBackupService.UsbRotationWarning(new Dictionary<string, OffsiteBackupService.UsbSeenDto> { ["A"] = Seen(20, 0), ["B"] = Seen(13, 6) }, now)); // dönüşümlü
        Assert.NotNull(OffsiteBackupService.UsbRotationWarning(new Dictionary<string, OffsiteBackupService.UsbSeenDto> { ["A"] = Seen(40, 0), ["B"] = Seen(39, 30) }, now)); // B bırakılmış
    }

    [Fact]
    public void Bulut_klasorleri_bulunur()
    {
        var root = Directory.CreateTempSubdirectory("hanci-users-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Ali", "OneDrive"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Ali", "YandexDisk"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Ali", "Documents"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Veli", "My Drive"));
            Directory.CreateDirectory(Path.Combine(root.FullName, "Public", "OneDrive"));
            var found = OffsiteBackupService.FindCloudFolders(root.FullName);
            Assert.Equal(3, found.Count);
            Assert.Contains(found, f => f.Provider == "OneDrive (Ali)" && f.Path.EndsWith(Path.Combine("OneDrive", "HanciYedek")));
            Assert.Contains(found, f => f.Provider.StartsWith("Yandex Disk"));
            Assert.Contains(found, f => f.Provider == "Google Drive (Veli)");
        }
        finally { root.Delete(true); }
    }
}
