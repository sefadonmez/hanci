<p align="center"><img src="assets/logo/hanci-logo-256.png" width="128" alt="Hancı logosu"></p>

# Hancı

**Ücretsiz ve açık kaynak restoran POS / adisyon sistemi.**
Windows masaüstü (WPF) · .NET 10 · PostgreSQL

## Özellikler
- Salon ve masa yönetimi, masa taşıma ve birleştirme, rezervasyon defteri
- Dokunmatik ekrana uygun sipariş alma, porsiyon ve seçenekler, ekran klavyesi
- Siparişleri hazırlama yerine göre **Mutfak / Bar** yazıcılarına ve **mutfak ekranına** yönlendirme
- Nakit, kart, yemek kartı, karışık ödeme, hesap bölme, bahşiş, indirim, ikram
- Paket servis ve gel-al, **Caller ID** (arayan müşteri ve son siparişleri ekrana gelir)
- **Veresiye** (cari hesap, limit, tahsilat) ve **sadakat puanı**
- Happy hour (saatli fiyat listesi), toplu fiyat güncelleme, Excel'den menü alma
- **Menü paketleri** (burger + patates + içecek seçimi), her parça kendi mutfak / bar fişine gider
- **Stok ve reçete**: satışta otomatik düşme, fire %, ara ürün üretimi, sayım, kritik stok uyarısı, **maliyet ve kâr raporu**
- **QR menü**: menü internette tek sayfa olarak yayınlanır (ücretsiz GitHub / Cloudflare Pages), menü değişince kendiliğinden güncellenir
- **Müşteri ekranı**: kasadaki ikinci monitörde adisyon, toplam ve para üstü; boştayken logo / kampanya
- Yönetici onaylı iptal ve ikram, tüm işlemlerin kaydı
- Kasa açılış/kapanış, gider defteri, para çekmecesi, gün sonu raporu
- Personel mesaisi, personel / yoğunluk raporları
- Otomatik yedekleme; şifreli dış kopyalar (NAS, bulut klasörü, USB) ve yedekten geri yükleme, KVKK araçları
- Birden fazla bilgisayar: **Ana PC** (sunucu) + **Garson PC'leri** + **Mutfak ekranı**

Sürüm notları: [surum-notlari](surum-notlari)

## Mimari
```
Ana PC: PostgreSQL + Hanci.Server (API + SignalR, Windows servisi)
   ▲ yerel ağ
   ├── Garson PC'leri  (Hanci.Desktop)
   ├── Kasa            (Hanci.Desktop)
   └── Mutfak ekranı   (Hanci.Desktop, mutfak ekranı modu)
```

| Proje | Görev |
|---|---|
| `src/Hanci.Domain` | Varlıklar (tablolar) ve iş kuralları |
| `src/Hanci.Infrastructure` | PostgreSQL erişimi (EF Core), migration'lar |
| `src/Hanci.Contracts` | Sunucu ↔ istemci veri modelleri |
| `src/Hanci.Server` | Ana PC servisi |
| `src/Hanci.Desktop` | WPF uygulaması (kasa / garson) |
| `tests/Hanci.Tests` | Otomatik testler |

Veritabanı tasarımı: [docs/VERITABANI.md](docs/VERITABANI.md)

## Geliştirici kurulumu
Gerekenler: .NET 10 SDK (veya daha yeni), PostgreSQL 16+.

1. PostgreSQL'de bir kullanıcı ve veritabanı oluşturun (ikisi de `hanci`).
2. Bağlantı bilgisini depoya değil, kullanıcı gizli ayarlarına yazın:
```powershell
dotnet tool restore
cd src/Hanci.Server
dotnet user-secrets set "ConnectionStrings:Hanci" "Host=localhost;Port=5432;Database=hanci;Username=hanci;Password=PAROLANIZ"
dotnet user-secrets set "Hanci:PgBinFolder" "C:\yol\pgsql\bin"   # yedekleme için pg_dump
$env:ASPNETCORE_ENVIRONMENT = "Development"; dotnet run
```
3. Sunucu ilk açılışta tabloları kendisi oluşturur. Yönetici PIN'i: **1234** (hemen değiştirin).
4. Masaüstü uygulaması: `dotnet run --project src/Hanci.Desktop`. Yönetim > Ayarlar'dan "Demo Restoran Yükle" ile deneyebilirsiniz.

> Windows'ta PostgreSQL 18 `0xC0000005` ile çöküyorsa sistemdeki Visual C++ çalışma zamanı eskidir.
> Güncel "Visual C++ 2015-2022 x64" paketini kurun veya güncel `msvcp140*.dll`/`vcruntime140*.dll` dosyalarını `pgsql\bin` içine koyun.

### Kısayollar (Windows)

- `Hanci-Baslat.bat`: açık Hancı pencerelerini kapatır, derler, sunucuyu ve programı açar.
- `Hanci-Derle.bat`: derler ve testleri çalıştırır.
- `Hanci-Paketle.ps1`: kurulum dosyasını ve imzalı güncelleme paketini hazırlar (bkz. [docs/YAYIN.md](docs/YAYIN.md)).
- VS Code: `Ctrl+Shift+B` derler; `Terminal > Run Task > Hancı: derle ve başlat` programı açar.

## Restorana kurulum

Tek kurulum dosyası vardır: `Hanci-Kurulum-x.y.z.exe`. Kurulumda bilgisayarın görevi seçilir:

- **Ana PC** (restoranda bir tane): sunucu, veritabanı (PostgreSQL, kurulumla gelir) ve program.
  Windows servisi olarak çalışır; bilgisayar açılınca kendiliğinden başlar. Güvenlik duvarında sadece yerel ağa izin verilir.
  Veriler ve yedekler `C:\ProgramData\Hanci` altındadır (sadece yöneticiler okuyabilir). Kaldırınca veriler silinmez.
- **Garson / kasa PC**: sadece program. Ana PC'yi ağda kendisi bulur.

İlk giriş PIN'i `1234`'tür; Yönetim > Personel ekranından hemen değiştirin.

## Caller ID (gelen arama)

Telefon çalınca Hancı ekranında arayan müşteri, adresi ve son siparişleri açılır.

1. Yönetim > Ayarlar > **Caller ID anahtarı**'na en az 12 karakterlik gizli bir anahtar yazın.
2. Santral, Caller ID cihazı veya ara yazılım, arama gelince Ana PC'de şu adresi çağırır:
   `http://ANA-PC-IP:5080/api/calls/incoming?key=ANAHTAR&phone=05321234567&line=1`
   (`POST` ile `{"phone":"...","line":"..."}` gövdesi de olur.)
3. Cihaz yoksa veya denemek için: **Aramalar > Elle Arama Gir**.

Aynı numara 20 saniye içinde tekrar bildirilirse yeni kayıt açılmaz.

## QR menü

Müşteri masadaki QR kodu okutunca menü telefonunda açılır (Wi-Fi veya mobil veri). Telefonlar Ana PC'ye hiç bağlanmaz:
Hancı sadece menü sayfasını (ürün adı, açıklama, fiyat, tükendi bilgisi) sizin GitHub deponuza yazar, sayfayı GitHub Pages veya Cloudflare Pages yayınlar.

1. GitHub'da ücretsiz hesap ve boş bir depo açın; depoda **Pages**'i açın (veya Cloudflare Pages'i depoya bağlayın).
2. Sadece o depoya **Contents: Read and write** izni olan bir *fine-grained* anahtar oluşturun.
3. Yönetim > **QR Menü**'ye depo bilgilerini, menü adresini ve anahtarı girip **Şimdi Yayınla**'ya basın. QR kodu oradan yazdırın.

Anahtar sadece Ana PC'de Windows şifrelemesiyle (DPAPI) saklanır, hiçbir ekrana geri gelmez ve depoya / yedeğe açık hâlde yazılmaz.
GitHub kullanmak istemezseniz **Sayfayı Dosyaya Kaydet** ile sayfayı alıp istediğiniz yere yükleyebilirsiniz.

## Müşteri ekranı

Kasaya ikinci bir monitör bağlayın (Windows'ta "Ekranları genişlet"), Yönetim > Yazıcı ve Cihazlar > **Müşteri Ekranı**'nı açın.
Adisyon veya ödeme ekranı açıkken müşteri ürünleri, toplamı ve para üstünü görür; boştayken restoran adı / logo ve kampanya yazısı gösterilir. Ayar o bilgisayara özeldir.

## Patron sayfası

Telefondan günün özeti: satış, açık hesaplar, ödemeler, iptal / ikram / indirim, kasadan çıkışlar, en çok satanlar, son 7 gün.
Sayfa salt-okunurdur; buradan hiçbir kayıt değiştirilemez.

1. Ana PC'ye ve telefona [Tailscale](https://tailscale.com) kurun, ikisinde de aynı hesapla giriş yapın.
2. Yönetim > **Patron Sayfası**'nda şifre belirleyin (en az 8 karakter) ve sayfayı açın.
3. Telefonda Tailscale açıkken ekrandaki QR kodu okutun (http://100.x.y.z:5082/patron).

Güvenlik:
- Modemde port açılmaz, bilgisayar internete açılmaz. Sayfa ayrı bir porttadır (ana port + 2) ve o portta sayfadan başka hiçbir şey yoktur.
- Sayfa açılınca güvenlik duvarına **yalnızca Tailscale adreslerinden** (100.64.0.0/10) izin veren bir kural eklenir; kapatınca kural silinir.
  Sunucu ayrıca isteğin Tailscale'den geldiğini kendisi de denetler: restoranın Wi-Fi'sindeki cihazlar (müşteriler dahil) sayfayı göremez.
- 5 hatalı şifrede giriş 15 dakika kilitlenir; denemeler işlem kaydına yazılır. Şifre değişince açık oturumlar kapanır.
- Tailscale hesabınızda iki adımlı doğrulamayı açın ve Tailscale **Funnel**'ı kullanmayın (Funnel bilgisayarı internete açar).
## Telegram gün sonu mesajı

Gün kapanınca satış, ödemeler, iptal / ikram / indirim, kasadan çıkışlar, kasa farkı ve en çok satanlar Telegram'a gelir.

1. Telegram'da **@BotFather**'a `/newbot` yazıp bir bot oluşturun; verdiği anahtarı Yönetim > **Telegram**'a yapıştırıp kaydedin.
2. Kendi botunuzu Telegram'da açıp **Başlat**'a basın, Hancı'da **Alıcıları Bul**'a basın.
3. "Gün kapanınca özet mesajı gönder"i işaretleyip kaydedin, **Deneme Mesajı** ile deneyin.

Hancı Telegram'a yalnızca mesaj gönderir; Telegram'dan komut almaz ve dışarıdan bağlantı kabul etmez.
Bot anahtarı yalnızca Ana PC'de Windows şifrelemesiyle (DPAPI) saklanır, hiçbir ekrana ve işlem kaydına yazılmaz.
Mesajlar Telegram'ın sunucularından geçer; satış rakamlarınızı orada istemiyorsanız özelliği açmayın.

## Güvenlik kontrolü

Yönetim > **Güvenlik** > **Kontrol Et**: ilk kurulum PIN'i ve kolay PIN'ler, yönetici sayısı, hatalı giriş denemeleri, yedek, yedek şifreleme, dış kopyalar ve fidye yazılımına karşı koruma,
Windows güvenlik duvarı, Uzak Masaüstü, antivirüs, SMB1, otomatik Windows oturumu, onay bekleyen cihazlar, Tailscale Funnel,
veritabanının ağa açık olup olmadığı, Hancı sürümü, patron sayfası ve Telegram.
Kontrol sadece bakar; hiçbir ayarı kendiliğinden değiştirmez. Her bulgu için ne yapılacağı yazılır.

## Yedek koruma (fidye yazılımına karşı)

Fidye yazılımı bilgisayardaki her şeyi (takılı USB diskler ve ağ klasörleri dahil) şifreleyebilir ve bulduğu yedekleri siler.
Yedeği gizlemek bu yüzden korumaz: korunan yedek, **Ana PC'nin silemediği** bir yerdeki yedektir.
Yönetim > **Yedek Koruma** sekmesi (ayarlar sadece Ana PC'nin başından değiştirilebilir):

- **Yedek parolası**: dışarı giden her kopya AES-256-GCM ile şifrelenir (`.hyedek`; anahtar parola + PBKDF2-SHA256, 600.000 tur).
  Dosya çalınsa bile açılamaz; değiştirilmiş veya yarım kalmış dosya geri yüklenmeden önce fark edilir.
  Parolayı kâğıda yazıp Ana PC'den ayrı saklayın: Ana PC giderse yedeği açmanın tek yolu odur.
- **NAS (SFTP, önerilen)**: Hancı için açılan NAS kullanıcısının **silme izni olmamalı**; NAS'ta anlık görüntü (snapshot) açık olmalı.
  "Bağlantıyı Test Et" deneme dosyası yazar, silmeyi ve üzerine yazmayı dener ve sonucu söyler. NAS'ın kimliği (SSH parmak izi)
  ilk bağlantıda kaydedilir; değişirse bağlanılmaz. Hancı NAS'ta hiçbir dosyayı silmez. Kurulum adımları sekmede yazılıdır.
- **Bulut klasörü**: OneDrive, Google Drive ("Dosyaları yansıt" modu), Yandex Disk veya Dropbox'ın bu bilgisayardaki klasörü.
  Hancı'da bulut şifresi saklanmaz. Bulut eski sürümleri bir süre sakladığı için fidye yazılımına karşı ikinci yol olur.
- **USB / ikinci disk**: takılı duran disk de şifrelenir. İki disk alıp haftada bir değiştirin; Hancı hep aynı disk takılıysa uyarır.
- **Yedekten geri yükle**: Windows'u temizleyin, Hancı'yı kurun, yönetici olarak girip yedeği seçin (şifreliyse parolasını girin).
  Önce dosyanın Hancı yedeği ve bu sürümle uyumlu olduğu kontrol edilir, şu anki verinin güvenlik yedeği alınır;
  geri yükleme başarısız olursa veriler o güvenlik yedeğine döner.

## Güvenlik

- **Yeni cihaz onayı**: ağa giren bir bilgisayar / tablet, yönetici Ana PC'de Yönetim > Yazıcı ve Cihazlar'dan **Onayla** demeden PIN ile giriş yapamaz
  (Ana PC'nin kendisi hariç). Müşteri Wi-Fi'sindeki bir telefon PIN deneyemez. Bekleyen cihaz ana menüde uyarı olarak görünür.
- PIN deneme kilidi her seferinde uzar (1, 2, 4 ... 60 dakika). Kapatılan personelin veya cihazın oturumu en geç 10 saniyede düşer.
- Sunucu SYSTEM yetkisiyle çalıştığı için yedek klasörü ve pg_dump yolu sadece bu bilgisayardaki yerel yollar olabilir (ağ paylaşımı kabul edilmez).
- Yedeğin dışarı gönderileceği yerler (NAS, bulut) ve yedekten geri yükleme sadece Ana PC'nin başından değiştirilebilir: yönetici PIN'ini ele geçiren biri yedeği başka yere yönlendiremez, eski bir yedeği yükleyip kayıtları silemez.
- Caller ID anahtarına da deneme kilidi uygulanır; anahtar işlem kaydına açık yazılmaz.
- Yönetim > **Güvenlik** sekmesi bu bilgisayarın durumunu tarar (bkz. Güvenlik kontrolü).

Bilinen sınır: garson PC'leri ile Ana PC arasındaki trafik yerel ağda şifresizdir (HTTP). Wi-Fi şifresini bilen biri ağı dinleyebilir.
Bu yüzden müşterilere **ayrı bir misafir ağı** verin; kasa ve garson bilgisayarları müşteri Wi-Fi'sinde olmasın.
## Mutfak ekranı

Yönetim > Yazıcı ve Cihazlar'da hazırlık yerinin **Mutfak ekranı** kutusunu işaretleyin. Yazıcı seçilmezse fişler sadece ekrana gider.
Mutfaktaki bilgisayara programı kurun; bağlantı ekranında "Bu bilgisayar mutfak ekranıdır" kutusunu işaretleyin. Giriş yapınca doğrudan mutfak ekranı açılır.
Aşçı **Hazır**'a dokununca siparişi alan garsonun ekranına bildirim gider.

## Güncelleme

- Ana PC günde bir kez yeni sürüm olup olmadığına bakar. Yeni sürüm varsa indirir ve ana menüde uyarı gösterir.
- Güncellemenin ne zaman kurulacağına yönetici karar verir: **Şimdi** ya da **Gün sonunda** (Z raporundan sonra).
- Kurulumdan önce veritabanı yedeklenir. Yeni sürüm açılmazsa yedek ve eski sürüm kendiliğinden geri yüklenir.
- İndirilen her dosya dijital imzayla doğrulanır. İmzası tutmayan dosya kurulmaz.
- Garson bilgisayarları yeni sürümü internetten değil **Ana PC'den** alır; bağlanırken kendilerini güncelleyip yeniden açılırlar.
- İnternet yoksa: Yönetim > Güncelleme > **Dosyadan güncelle** (USB bellekteki `surum.json`, `surum.json.sig` ve kurulum dosyası).

Yeni sürüm hazırlamak için: [docs/YAYIN.md](docs/YAYIN.md)

## Lisans
**GPL-3.0**: Hancı her zaman ücretsiz ve sınırsızdır. Herkes kullanabilir, değiştirebilir, dağıtabilir.
Değiştirilmiş sürümü dağıtan kişi de kaynak kodunu aynı lisansla açmak zorundadır.
Yani kimse Hancı'yı alıp kapalı, ücretli bir ürüne çeviremez. Ayrıntılar: [LICENSE](LICENSE)

## Not
Hancı resmî mali fiş kesmez. Adisyon ve bilgi fişi basar; mali fiş yazarkasa POS'tan (ÖKC) kesilir.
