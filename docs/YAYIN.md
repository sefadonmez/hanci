# Yeni sürüm yayınlama

Bu rehber, Hancı'nın yeni bir sürümünü hazırlayıp restoranlara ulaştırmak içindir.

## Bir kerelik hazırlık

1. **Inno Setup 6** (ücretsiz): `winget install JRSoftware.InnoSetup`
2. **PostgreSQL ikili dosyaları**: Varsayılan olarak geliştirme veritabanının klasörü kullanılır (`%LOCALAPPDATA%\HanciDev\pgsql`).
   Başka bir klasör kullanmak için `HANCI_PGSQL` ortam değişkenini ayarlayın.
3. **İmza anahtarı**: `%USERPROFILE%\.hanci\guncelleme-imza.pem`
   - Bu **özel** anahtardır ve gizlidir. Depoya konmaz (`.gitignore` engeller).
   - Programa gömülü **açık** anahtar `src/Hanci.Contracts/guncelleme-imza.pub.pem` dosyasıdır.
   - Özel anahtarı mutlaka **yedekleyin** (şifreli bir USB bellek veya parola yöneticisi gibi).
     Kaybolursa kurulu restoranlar yeni güncellemeleri kabul etmez. Yeni anahtarla çıkan sürümü her restorana bir kez elle kurmak gerekir.
   - Başka bir yerde tutmak için `HANCI_IMZA_ANAHTARI` ortam değişkenini ayarlayın.

## Her sürümde

1. `Directory.Build.props` içindeki `<Version>` değerini artırın (örn. `1.0.0` → `1.1.0`).
2. Sürüm notlarını `surum-notlari/1.1.0.txt` dosyasına yazın. Bu metin restoranda "Neler değişti" başlığı altında görünür.
3. Paketi hazırlayın:
   ```
   powershell -ExecutionPolicy Bypass -File Hanci-Paketle.ps1
   ```
   Çıktı `artifacts/yayin/1.1.0/` klasöründedir:
   - `Hanci-Kurulum-1.1.0.exe`: hem ilk kurulum hem güncelleme için tek dosya
   - `surum.json`: sürüm bilgisi (sürüm, notlar, kurulum dosyasının özeti)
   - `surum.json.sig`: `surum.json`'un imzası
   Paketleme iki kez **sır taraması** yapar (`Hanci-SirTarama.ps1`): derlemeden önce depodaki dosyalarda, kurulum dosyasından önce pakete girecek dosyalarda.
   Özel anahtar, geliştirme veritabanı şifresi, kişisel e-posta, GitHub / Telegram anahtarı gibi bir şey bulursa paketleme durur ve sadece dosya adını yazar (sırrın kendisini göstermez).
   Kendi gizli kelimelerinizi `%USERPROFILE%\.hanci\gizli-kelimeler.txt` dosyasına (her satıra bir tane) ekleyebilirsiniz. Commit'ten önce elle de çalıştırılabilir:
   `powershell -ExecutionPolicy Bypass -File Hanci-SirTarama.ps1`
4. Bu üç dosyayı GitHub'da yeni bir **Release**'e ekleyin (etiket: `v1.1.0`).

## Restoranlar güncellemeyi nereden alır?

Ana PC'deki **Yönetim > Güncelleme > Güncelleme adresi** alanında `surum.json`'un bulunduğu adres yazar.
GitHub Releases için bu adres şöyledir:

```
https://github.com/<kullanici>/<depo>/releases/latest/download/
```

Bu adres her zaman en son sürümü gösterir. Hancı'nın adresi
`https://github.com/sefadonmez/hanci/releases/latest/download/` olup `SettingsService.Defaults[SettingKeys.UpdateUrl]` içinde yazılıdır.
Yeni kurulumlar bu adresle hazır gelir. Restoran isterse Yönetim > Güncelleme ekranından değiştirebilir.

Adres bir klasör de olabilir, örneğin ağ paylaşımı. Deneme amacıyla `artifacts\yayin\1.1.0` gibi yerel bir klasör de yazılabilir.

## Güvenlik

- Ana PC yalnızca imzası doğrulanan `surum.json`'u kabul eder. Kurulum dosyasının SHA-256 özeti de bu imzalı dosyanın içindedir.
  Biri dosyalardan birini değiştirirse güncelleme kurulmaz.
- Garson PC'ler program paketini Ana PC'den alır. Bu paketin `program.json` dosyası da aynı anahtarla imzalıdır.

## Güncelleme sırasında neler olur?

1. Yönetici **Şimdi güncelle** düğmesine basar ya da gün sonu (Z raporu) alınır.
2. Ana PC veritabanının yedeğini alır. Bundan sonra gelen yazma istekleri reddedilir ve cihazlar bekleme ekranına geçer.
3. Güncelleyici (`Hanci.Guncelleyici.exe`) sunucuyu durdurur ve kurulum dosyasını sessiz modda çalıştırır.
   - Kurulum dosyası `/GUNCELLEME` parametresiyle çalışır.
   - Bu modda yalnızca sunucu dosyaları değişir; PostgreSQL ve program klasörüne dokunulmaz.
4. Güncelleyici, sunucunun yeni sürümle açılmasını en çok 4 dakika bekler.
   - **Açılırsa:** Güncelleme tamamdır. Programlar bağlanırken kendilerini Ana PC'den günceller.
   - **Açılmazsa:** Veritabanı yedekten geri yüklenir, eski sürümün kurulum dosyası tekrar çalıştırılır (`C:\ProgramData\Hanci\Guncelleme\kurulum`).
5. Sonuç Yönetim > Güncelleme ekranında ve işlem kaydında görünür. Ayrıntılı günlük: `C:\ProgramData\Hanci\Guncelleme\guncelleme.log`
