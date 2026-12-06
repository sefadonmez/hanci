using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Hanci.Server.Services;

/// <summary>Parola yanlış, dosya bozuk veya eksik: şifreli yedek açılamadı.</summary>
public sealed class BackupDecryptException(string message) : Exception(message);

/// <summary>
/// Dışarıya (USB, bulut, NAS) giden yedeklerin şifrelenmesi. Dosya çalınsa bile parola olmadan açılamaz;
/// değiştirilmiş, kesilmiş veya parçaları yer değiştirmiş bir dosya geri yüklenmeden önce fark edilir.
///
/// Biçim (.hyedek):
///   üst bilgi: "HANCIYDK" (8) · sürüm (1) · PBKDF2 tur sayısı (4, LE) · tuz (16) · nonce öneki (8)
///   parçalar:  son mu (1) · uzunluk (4, LE) · şifreli veri · etiket (16)
/// Anahtar: PBKDF2-SHA256(parola, tuz) → AES-256-GCM. Her parçanın nonce'u = önek + parça sırası; ek doğrulanan veri
/// = üst bilgi + parça sırası + "son mu". Böylece parçalar sıralanamaz, dosya ortasından kesilemez, sona ekleme yapılamaz.
/// </summary>
public static class BackupCrypto
{
    public const string Extension = ".hyedek";
    public const int MinPasswordLength = 10;
    public const int DefaultIterations = 600_000;
    private const int MinIterations = 100_000, MaxIterations = 10_000_000;
    private const int ChunkSize = 1 << 20;
    private const int TagSize = 16, HeaderSize = 8 + 1 + 4 + 16 + 8;
    private const byte FormatVersion = 1;
    private static ReadOnlySpan<byte> Magic => "HANCIYDK"u8;

    public static bool IsEncrypted(string file)
    {
        Span<byte> head = stackalloc byte[8];
        using var f = File.OpenRead(file);
        return f.ReadAtLeast(head, 8, throwOnEndOfStream: false) == 8 && head.SequenceEqual(Magic);
    }

    public static string? ValidatePassword(string? password) =>
        password is null || password.Length < MinPasswordLength ? $"Yedek parolası en az {MinPasswordLength} karakter olmalı."
        : password.Trim().Length != password.Length ? "Yedek parolası boşlukla başlayıp bitmemeli."
        : password.Distinct().Count() < 4 ? "Yedek parolası çok basit (aynı karakterler tekrar ediyor)."
        : null;

    public static async Task EncryptAsync(Stream input, Stream output, string password, CancellationToken ct, int iterations = DefaultIterations)
    {
        var header = new byte[HeaderSize];
        Magic.CopyTo(header);
        header[8] = FormatVersion;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(9), iterations);
        RandomNumberGenerator.Fill(header.AsSpan(13, 16 + 8));
        using var aes = new AesGcm(DeriveKey(password, header.AsSpan(13, 16), iterations), TagSize);
        await output.WriteAsync(header, ct);

        var plain = new byte[ChunkSize];
        var cipher = new byte[ChunkSize];
        var tag = new byte[TagSize];
        var prefix = new byte[5];
        for (uint index = 0; ; index++)
        {
            var n = await input.ReadAtLeastAsync(plain, ChunkSize, throwOnEndOfStream: false, ct);
            var last = n < ChunkSize;
            aes.Encrypt(Nonce(header, index), plain.AsSpan(0, n), cipher.AsSpan(0, n), tag, Aad(header, index, last));
            prefix[0] = last ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(1), n);
            await output.WriteAsync(prefix, ct);
            await output.WriteAsync(cipher.AsMemory(0, n), ct);
            await output.WriteAsync(tag, ct);
            if (last) break;
        }
        await output.FlushAsync(ct);
    }

    public static async Task DecryptAsync(Stream input, Stream output, string password, CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        if (await input.ReadAtLeastAsync(header, HeaderSize, throwOnEndOfStream: false, ct) != HeaderSize || !header.AsSpan(0, 8).SequenceEqual(Magic))
            throw new BackupDecryptException("Bu dosya Hancı'nın şifreli yedeği değil.");
        if (header[8] != FormatVersion)
            throw new BackupDecryptException("Bu yedek daha yeni bir Hancı sürümüyle şifrelenmiş. Önce Hancı'yı güncelleyin.");
        var iterations = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(9));
        if (iterations is < MinIterations or > MaxIterations) throw new BackupDecryptException("Yedek dosyası bozuk (üst bilgi).");
        using var aes = new AesGcm(DeriveKey(password, header.AsSpan(13, 16), iterations), TagSize);

        var cipher = new byte[ChunkSize];
        var plain = new byte[ChunkSize];
        var tag = new byte[TagSize];
        var prefix = new byte[5];
        for (uint index = 0; ; index++)
        {
            if (await input.ReadAtLeastAsync(prefix, 5, throwOnEndOfStream: false, ct) != 5)
                throw new BackupDecryptException("Yedek dosyası eksik: kopyalama yarıda kalmış olabilir.");
            var last = prefix[0] switch { 1 => true, 0 => false, _ => throw new BackupDecryptException("Yedek dosyası bozuk.") };
            var n = BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(1));
            if (n < 0 || n > ChunkSize || (!last && n != ChunkSize)) throw new BackupDecryptException("Yedek dosyası bozuk.");
            if (await input.ReadAtLeastAsync(cipher.AsMemory(0, n), n, throwOnEndOfStream: false, ct) != n
                || await input.ReadAtLeastAsync(tag, TagSize, throwOnEndOfStream: false, ct) != TagSize)
                throw new BackupDecryptException("Yedek dosyası eksik: kopyalama yarıda kalmış olabilir.");
            try { aes.Decrypt(Nonce(header, index), cipher.AsSpan(0, n), tag, plain.AsSpan(0, n), Aad(header, index, last)); }
            catch (AuthenticationTagMismatchException)
            {
                throw new BackupDecryptException(index == 0 ? "Parola yanlış (ya da dosya bozuk)." : "Yedek dosyası bozuk: içeriği değiştirilmiş.");
            }
            await output.WriteAsync(plain.AsMemory(0, n), ct);
            if (last) break;
        }
        if (await input.ReadAsync(new byte[1], ct) != 0) throw new BackupDecryptException("Yedek dosyasının sonuna fazladan veri eklenmiş.");
        await output.FlushAsync(ct);
    }

    private static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Nonce(byte[] header, uint index)
    {
        var nonce = new byte[12];
        header.AsSpan(29, 8).CopyTo(nonce);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8), index);
        return nonce;
    }

    private static byte[] Aad(byte[] header, uint index, bool last)
    {
        var aad = new byte[HeaderSize + 5];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(HeaderSize), index);
        aad[^1] = last ? (byte)1 : (byte)0;
        return aad;
    }
}
