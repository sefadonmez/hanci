# Hancı — Veritabanı Tasarımı (v1.0)

**Veritabanı:** PostgreSQL · **Erişim:** EF Core 10 (Npgsql) · **Adlandırma:** `snake_case`
Tablo şemasının tam SQL hâli: [schema.sql](schema.sql) (migration'dan otomatik üretilir, elle düzenlenmez).

## Temel kararlar

| Karar | Neden |
|---|---|
| **Kimlikler Guid v7** | Zamana göre sıralı olduğu için indeks dostu. İstemcide üretilebilir (ileride çevrimdışı çalışma). Şubeler birleşince çakışmaz. |
| **Satış anı kopyası** | Adisyon kalemine ürün adı, porsiyon, fiyat ve KDV kopyalanır. Menüde fiyat değişse de geçmiş adisyonlar ve raporlar değişmez. |
| **Silme yok, pasife alma var** | Ürün, kullanıcı, masa gibi kayıtlar `is_active = false` yapılır. Ödemeler silinmez, iptal (`voided`) edilir. İşlem kaydı hiç silinmez. |
| **Kurallar veritabanında** | Kritik kurallar uygulamaya bırakılmaz, veritabanı da zorlar (aşağıda). İki garson aynı anda işlem yapsa bile veri bozulmaz. |
| **Çakışma koruması** | `checks`, `business_days`, `stock_items` tablolarında PostgreSQL `xmin` sütunu sürüm numarası olarak kullanılır. Aynı adisyonu iki kişi aynı anda değiştirirse ikincisi uyarı alır. |
| **Para hassasiyeti** | Para `numeric(12,2)`, miktar `numeric(14,3)`, birim maliyet `numeric(18,6)`. `float` kullanılmaz; kuruş kaybı olmaz. |
| **İş günü** | Satışlar takvim gününe değil **iş gününe** bağlıdır. Gece 02:00'de kapanan bir bar için doğru Z raporu böyle çıkar. |

## Veritabanının zorladığı kurallar

| Kural | Nasıl |
|---|---|
| Bir masada aynı anda **tek açık adisyon** | `ux_checks_one_open_per_table` (koşullu benzersiz indeks) |
| Aynı anda **tek açık iş günü** | `ux_business_days_one_open` |
| Bir kasada aynı anda **tek açık kasa oturumu** | `ux_cash_sessions_one_open_per_terminal` |
| Adisyon numarası gün içinde tekil | `(business_day_id, check_no)` benzersiz |
| Masaya servis adisyonunun masası olmalı | `ck_checks_table_for_dine_in` |
| Tek varsayılan fiyat listesi | koşullu benzersiz indeks |
| Reçete satırının tek sahibi (ürün **ya da** ara ürün) | `ck_recipe_lines_single_owner` |
| Miktar > 0, ödeme > 0, fiyat ≥ 0, fire %0–99 | `CHECK` kısıtları |

## Tablolar (37)

### 1. Güvenlik ve cihazlar
| Tablo | Açıklama |
|---|---|
| `roles` | Admin, Kasiyer, Garson… |
| `role_permissions` | Rolün yetkileri (iptal, ikram, indirim, rapor, gün sonu…) |
| `users` | Personel. Hızlı giriş için PIN, yönetim için şifre (ikisi de hash'li) |
| `terminals` | Bağlı cihazlar: Ana PC, Garson PC, Mutfak ekranı. Her cihazın adisyon yazıcısı |

### 2. Salon ve masalar
| Tablo | Açıklama |
|---|---|
| `areas` | Bahçe, İç salon, Teras. Bölgeye özel fiyat listesi atanabilir |
| `dining_tables` | Masa: kapasite, salon planındaki konumu, şekli. Doluluk ayrı tutulmaz; açık adisyonu varsa doludur |

### 3. Menü
| Tablo | Açıklama |
|---|---|
| `categories` | Kategori (alt kategori destekli), buton rengi, **varsayılan hazırlama yeri** |
| `products` | Ürün, KDV, resim, **tükendi** işareti, hazırlama yeri istisnası |
| `product_portions` | Porsiyonlar (Normal / Yarım / 1,5). **Reçete çarpanı** ile stok etkisi |
| `price_lists` / `product_prices` | Fiyat listeleri (Salon, Paket, Happy Hour) × porsiyon fiyatı |
| `modifier_groups` / `modifiers` | Seçenekler: "Ekstralar", "Çıkarılacaklar". Fiyat farkı ve stok etkisi |
| `product_modifier_groups` | Hangi ürün hangi seçenek grubunu kullanır |

### 4. Yazdırma ve sipariş yönlendirme
| Tablo | Açıklama |
|---|---|
| `printers` | Ağ (IP:9100) veya Windows yazıcısı, 58/80 mm, **yedek yazıcı** |
| `preparation_stations` | Hazırlama yeri: Mutfak, Bar, Tatlı → yazıcısı / mutfak ekranı |
| `kitchen_tickets` / `kitchen_ticket_lines` | Mutfak/bar fişi **kuyruğu**. Yeni veya İPTAL fişi. Yazıcı kapalıysa fiş kaybolmaz, tekrar denenir |

### 5. Adisyon ve ödeme
| Tablo | Açıklama |
|---|---|
| `checks` | Adisyon: masa / paket / gel-al, garson, kişi sayısı, tutarlar |
| `check_items` | Kalemler: satış anı kopyası, durum (bekliyor / gönderildi / iptal), **ikram**, iptal sebebi ve **onaylayan yönetici**, masa aktarma izi |
| `check_item_modifiers` | Kaleme seçilen seçenekler |
| `check_discounts` | İndirimler (% veya TL), sebep, onaylayan |
| `payment_methods` | Nakit, Kart, Multinet, Sodexo… (kullanıcı tanımlar) |
| `payments` | Ödemeler: karışık ödeme, para üstü, iptal izi |
| `payment_allocations` | Ürün bazlı hesap bölmede ödemenin kapsadığı kalemler |

### 6. Kasa ve gün sonu
| Tablo | Açıklama |
|---|---|
| `business_days` | İş günü: açılış/kapanış (Z raporu bunun üzerinden) |
| `cash_sessions` | Kasa oturumu: açılış tutarı, beklenen ve **sayılan** nakit → kasa farkı |
| `cash_movements` | Kasaya para girişi/çıkışı ("Ekmekçiye 300 TL") |

### 7. Stok, reçete, maliyet *(tablolar v1.0'da, ekranlar v1.3'te)*
| Tablo | Açıklama |
|---|---|
| `stock_items` | Hammadde ve **ara ürün** (sos, harç). Gram/ml/adet. **Ağırlıklı ortalama maliyet** |
| `recipe_lines` | Reçete: miktar + **fire %** |
| `stock_movements` | Her hareket: alış, satış, zayi, üretim, sayım farkı |

### 8. Sistem
| Tablo | Açıklama |
|---|---|
| `audit_logs` | **İşlem kaydı**: kim, ne zaman, hangi cihazdan, ne yaptı (detay JSON) |
| `settings` | Restoran adı, servis ücreti %, kuver, fiş başlığı, yedek klasörü… |

### 9. Müşteri hesabı, arama, rezervasyon, mesai *(v1.2)*
| Tablo | Açıklama |
|---|---|
| `customers` (yeni alanlar) | Veresiye **bakiyesi** ve **limiti**, **sadakat puanı**, KVKK **onay** zamanı |
| `customer_transactions` | Veresiye ve puan hareketleri: satış, tahsilat, puan kazanma/harcama, iptal, elle düzeltme. Bakiye bu hareketlerin toplamıdır |
| `call_logs` | Gelen aramalar (Caller ID): numara, eşleşen müşteri, bağlandığı sipariş |
| `reservations` | Rezervasyon: ad, telefon, kişi, saat, süre, masa, durum (bekleniyor / geldi / iptal / gelmedi) |
| `staff_shifts` | Personel mesaisi: giriş-çıkış. Kişi başına tek açık mesai (`ux_staff_shifts_one_open_per_user`) |

Diğer v1.2 alanları: `payments.tip_amount` (bahşiş), `kitchen_tickets.ready_at` (mutfak ekranında "hazır"),
`price_lists.active_from / active_to / active_days` (happy hour), `preparation_stations.uses_kitchen_display`.

## İlişki diyagramı (çekirdek)

```mermaid
erDiagram
    areas ||--o{ dining_tables : "içerir"
    dining_tables ||--o{ checks : "açık adisyon (en fazla 1)"
    business_days ||--o{ checks : ""
    users ||--o{ checks : "garson"
    checks ||--o{ check_items : ""
    checks ||--o{ check_discounts : ""
    checks ||--o{ payments : ""
    check_items ||--o{ check_item_modifiers : ""
    products ||--o{ check_items : ""
    categories ||--o{ products : ""
    products ||--o{ product_portions : ""
    product_portions ||--o{ product_prices : ""
    price_lists ||--o{ product_prices : ""
    preparation_stations ||--o{ categories : "varsayılan"
    preparation_stations ||--o{ kitchen_tickets : ""
    printers ||--o{ preparation_stations : ""
    checks ||--o{ kitchen_tickets : ""
    kitchen_tickets ||--o{ kitchen_ticket_lines : ""
    payment_methods ||--o{ payments : ""
    cash_sessions ||--o{ payments : ""
    business_days ||--o{ cash_sessions : ""
    products ||--o{ recipe_lines : "reçete"
    stock_items ||--o{ recipe_lines : "malzeme"
    stock_items ||--o{ stock_movements : ""
```

## Sipariş akışı (örnek: 1 rakı + 1 kebap)

1. Garson masayı açar → `checks` (status = Açık). Masada açık adisyon varsa veritabanı ikincisine izin vermez.
2. Ürünler eklenir → `check_items` (status = Bekliyor). Kaleme `preparation_station_id` yazılır: ürünün kendi ayarı, yoksa kategorinin ayarı.
3. **Gönder** → kalemler hazırlama yerine göre gruplanır. Her yer için bir `kitchen_tickets` kaydı açılır (Bar fişi, Mutfak fişi). Kalemler "Gönderildi" olur.
4. Yazdırma servisi kuyruktaki fişleri basar. Basamazsa yedek yazıcıyı dener, olmazsa Ana PC'de uyarı gösterir.
5. Gönderilmiş kalem iptal edilirse → yetki/onay istenir, `reason` ve `approved_by_id` yazılır, ilgili yere **İPTAL fişi** gider, `audit_logs`'a kaydedilir.
6. Ödeme → `payments` (bir veya birden fazla). Ödenen toplam ≥ adisyon toplamı olunca adisyon kapanır ve masa boşalır.
