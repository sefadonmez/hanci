<p align="center"><img src="assets/logo/hanci-logo-256.png" width="128" alt="Hancı logosu"></p>

# Hancı

**Ücretsiz ve açık kaynak restoran POS / adisyon sistemi.**
Windows masaüstü (WPF) · .NET 10 · PostgreSQL

> 🚧 Geliştirme aşamasında: v1.0 henüz yayınlanmadı.

## Neler yapacak (v1.0)
- Salon ve masa yönetimi, masa taşıma ve birleştirme
- Dokunmatik ekrana uygun sipariş alma, porsiyon ve seçenekler
- Siparişleri hazırlama yerine göre **Mutfak / Bar** yazıcılarına otomatik yönlendirme
- Nakit, kart, yemek kartı, karışık ödeme, hesap bölme, indirim, ikram
- Yönetici onaylı iptal ve ikram, tüm işlemlerin kaydı
- Kasa açılış/kapanış, gün sonu raporu
- Otomatik yedekleme
- Birden fazla bilgisayar: **Ana PC** (sunucu) + **Garson PC'leri**

## Mimari
```
Ana PC: PostgreSQL + Hanci.Server (API + SignalR, Windows servisi)
   ▲ yerel ağ
   ├── Garson PC'leri  (Hanci.Desktop)
   ├── Kasa            (Hanci.Desktop)
   └── Mutfak ekranı   (v1.1)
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
