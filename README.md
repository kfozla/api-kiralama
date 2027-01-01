# Nastaria API

<p align="center">
  <img alt="ASP.NET Core 8" src="https://img.shields.io/badge/ASP.NET_Core-8-152B46?style=flat-square&logo=dotnet&logoColor=white">
  <img alt="Entity Framework Core 8" src="https://img.shields.io/badge/EF_Core-8-18566B?style=flat-square">
  <img alt="MySQL 8.4" src="https://img.shields.io/badge/MySQL-8.4-147D80?style=flat-square&logo=mysql&logoColor=white">
  <img alt="SignalR" src="https://img.shields.io/badge/SignalR-152B46?style=flat-square">
</p>

<p align="center">
  <a href="#kurulum">Kurulum</a> ·
  <a href="#katalog">Katalog</a> ·
  <a href="#web-ve-seo">Web ve SEO</a> ·
  <a href="#entegrasyonlar">Entegrasyonlar</a> ·
  <a href="#api">API</a> ·
  <a href="#mimari">Mimari</a> ·
  <a href="#ec2">EC2</a> ·
  <a href="#kontroller">Kontroller</a>
</p>

Nastaria API, [Next.js yönetim panelinin](https://github.com/kfozla/Nastaria) kullandığı **ASP.NET Core** servisidir. Bir villanın hangi tarihlerde kiralanabileceğini, konaklamanın ne kadar tutacağını ve villanın hangi listelerde yer alacağını hesaplar. Rezervasyon, mesajlaşma ve faturalama işlemlerini aynı portföy üzerinden yürütür.

| Alan | API’nin sorumluluğu |
| --- | --- |
| **Portföy** | Villa, bölge, ev sahibi ve özellik kayıtları, S3 fotoğrafları, Excel önizleme ve aktarım, toplu düzenleme |
| **Takvim ve satış** | Fiyat dönemleri, indirimler, blokeler, iCal eşitlemesi, müsaitlik sorguları, paylaşılabilir teklifler ve rezervasyonlar |
| **Operasyon** | WhatsApp ve Instagram hesap bağlantıları, gelen mesajlar, personel devri, SMS kuyruğu ve hatırlatmalar |
| **Yapay zekâ** | İlan analizi, Drive fotoğraf aktarımı, satış görüşmeleri, model kullanımı ve ortak bütçe |
| **Muhasebe** | Komisyonlar, sabit ve tek seferlik giderler, kâr ve zarar, Excel raporları, NES e-Fatura ve e-Arşiv işlemleri |
| **Katalog ve web** | Özellik grupları, konuma göre mesafeler, kurallar, hizmetler, otomatik kategoriler, özel listeler, web içerikleri ve SEO adresleri |
| **Yönetim** | Kullanıcılar, işletme bilgileri, banka hesapları ve entegrasyon profilleri |

> [!NOTE]
> `/api/web/*` panel oturumu gerektirir. Bu sürümde içerik yönetimi ve vitrin önizlemeleri çalışır. Müşteriye açık katalog API’si ve HTML üretecek müşteri sitesi sonraki aşamadadır.

## Kurulum

### 1. Projeyi derleyin

[Proje dosyası](./api-kiralama.csproj) .NET 8, EF Core 8.0.22 ve Pomelo MySQL sağlayıcısını kullanır. Yerel geliştirme için .NET 8 SDK, MySQL 8.4 ve EF Core CLI gerekir. Komutları `api-kiralama.csproj` dosyasının bulunduğu dizinde çalıştırın.

```bash
dotnet restore
dotnet build
dotnet ef --version
```

`dotnet ef` kurulu değilse bir kez `dotnet tool install --global dotnet-ef --version 8.0.22` çalıştırın. Projede ayrı bir frontend derleme adımı yoktur.

### 2. Yerel ayarları tanımlayın

> [!WARNING]
> API açılırken arka plan servisleri de başlar. Geliştirme için boş bir test veritabanı kullanın. Canlı veritabanının kopyası etkin bağlantılar, kuyrukta bekleyen SMS’ler veya müşteri görüşmeleri içerebilir. Panelden kaydedilmiş ayarlar ilk kurulum değerlerinin önüne geçebilir.

Aşağıdaki örnek Bash ve Zsh içindir. Test veritabanını ve kullanıcıyı kendi ortamınıza göre düzenleyin. Parolayı depoya yazmayın. API, ortam değişkenlerini doğrudan okur.

```bash
export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__DefaultConnection='Server=127.0.0.1;Port=3306;Database=nastaria_dev;User=nastaria_dev;Password=BURAYI_DEGISTIR'
export MYSQL_CONNECTION="$ConnectionStrings__DefaultConnection"
export Jwt__Issuer='nastaria-local'
export Jwt__Secret="$(openssl rand -hex 32)"
export Auth__AllowedOrigins__0='http://localhost:3000'
export AWS__S3__BucketName='kendi-test-bucket-adiniz'

export Nes__Aktif=false
export Nes__Ortam=Test
export Nes__Canli__MaliOnay=false
export Netgsm__Sandbox=true
export Netgsm__ProductionAllowed=false
export AiSatis__Enabled=false
export AiSatis__LiveSend=false
```

| Ayar | Nasıl kullanılır? |
| --- | --- |
| `ConnectionStrings__DefaultConnection` | Çalışan API’nin veritabanını [Program.cs](./Program.cs) belirler. |
| `MYSQL_CONNECTION` | [AppDbContextFactory](./Data/AppDbContextFactory.cs) EF komutlarında önce bu değeri okur. Boşsa uygulamanın bağlantı dizesini kullanır. Yanlış şemaya migration uygulamamak için iki hedefi eşleştirin. |
| `Jwt__Secret` ve `Jwt__Issuer` | JWT oluşturma ve doğrulama ayarlarıdır. Issuer değeri audience olarak da kullanılır. Örnek her çalıştırıldığında yeni bir yerel anahtar üretir. Dağıtımda kalıcı bir gizli değer kullanın. |
| `Auth__AllowedOrigins__0` | Giriş, yenileme ve çıkış isteklerinin `Origin` kontrolünde kullanılır. Ek adresler için `__1`, `__2` şeklinde devam edin. [CORS listesi](./Program.cs) ayrıca tanımlıdır. Panel adresi her iki listede de bulunmalıdır. |
| `AWS__S3__BucketName` | Fotoğraf, özellik görseli ve banka dosyası servisleri için gerekir. S3 istemcisi `eu-north-1` bölgesine bağlıdır. EC2’de ilgili bucket yetkilerini instance rolüne verin. |
| `Ical__AllowedHosts__0` | İzin verilen iCal sunucusunun alan adı. Her ek sunucuyu ayrı bir dizi elemanı olarak tanımlayın. |

**Kalıcı anahtarlar.** Uygulama, Data Protection anahtarlarını `/var/lib/goksoft/dataprotection-keys` altında, `GoksoftInstagram` uygulama adıyla kullanır. Servis hesabının dizine okuyup yazabildiğini doğrulayın. Yerelde bu dizin kullanılamıyorsa [Program.cs](./Program.cs) içindeki yolu geliştirme ortamına özel, yazılabilir ve kalıcı bir konuma uyarlayın. Üretimde anahtar dizinini dağıtım klasöründen ayrı tutun ve erişimi kısıtlı olarak yedekleyin. Anahtar kaybı, veritabanındaki korumalı bağlantı bilgilerinin okunmasını engelleyebilir.

> [!NOTE]
> Yerel çalıştırmada Data Protection, anahtar dosyaları için XML şifreleyicisi yapılandırılmadığı uyarısını verebilir. Üretimde anahtarların depolama korumasını ve dizin izinlerini ayrıca doğrulayın.

### 3. Veritabanını hazırlayın

Önce `MYSQL_CONNECTION` ile çalışan API’nin aynı test veritabanını kullandığını doğrulayın. [Migrations](./Migrations) dizinindeki değişiklikleri ve hedef veritabanına uygulanmış sürümleri karşılaştırın.

```bash
dotnet ef migrations list
dotnet ef migrations has-pending-model-changes
```

İlk komut migration listesini, ikincisi **model ile son snapshot arasındaki farkı** gösterir. Modelin snapshot ile eşleşmesi, bütün migration’ların hedef veritabanına uygulandığı anlamına gelmez.

| Şema değişikliği | Eklenen işlev |
| --- | --- |
| `20261224110534_AddAiSatisV1` | Satış asistanı, konuşmalar ve görevler |
| `20261225112222_fatura` ve `20261226115012_fatura2` | Fatura kayıtları ve NES yönetimi |
| `20261226122233_aienvvarmigration` | Panelden yönetilen yapay zekâ ayarları |
| `20261226160502_netgsmaienv` | Netgsm profili ve SMS ayar sürümü |
| `20261226163120_aimaliyet` | `AiButce` tablosu, başlangıç kaydı ve `AiKullanimlar` tablosu |
| `20261227101003_metaayar` | Panelden yönetilen Meta bağlantısı |
| `20261231203538_seo` | Villa SEO kayıtları ve adres geçmişi |
| Emlak tanımları ve villa tercihleri | Özellik grupları, çevredeki yerler, ev kuralları ve hizmetler |
| Web sitesi yönetimi | `WebKayitlari`, `WebUyelik` ve içerikler için genişletilen `SeoAdresleri` |

<details>
<summary><strong>SEO sürümünden yükseltme ve eksik migration kontrolü</strong></summary>

Emlak tanımları ve web yönetimi için migration adları kurulumunuza göre değişebilir. Önce ekibin oluşturduğu migration dosyalarını ve güncel snapshot’ı alın. Mevcut değişiklikler için tekrar migration oluşturmayın.

İlk geçişte eski özellik gruplarını kontrol edin. Başlangıç grupları `0` Genel, `1` Mutfak, `2` Salon ve `3` Havuz ve Bahçe olarak eşlenir.

```sql
SELECT Kategori, COUNT(*) AS Adet
FROM EmlakOzellikleri
WHERE Kategori IS NULL OR Kategori NOT IN (0, 1, 2, 3)
GROUP BY Kategori;
```

Sonuç varsa eski grup numaralarını koruyacak eşlemeyi hazırlayın. Bekleyen model değişiklikleri gerçekten henüz hiçbir migration’a alınmadıysa geliştirme ortamında kapsama uygun **tek** migration oluşturun. Örneğin yalnız web yönetimi eksikse `dotnet ef migrations add WebSitesiYonetimi` kullanın.

- Tanımlar geçişinde eski `EmlakOzellikleri.Kategori` değerleri ve villa bağlantıları korunur.
- Web geçişinde `SeoAdresleri.EmlakId` boş değer kabul eder. `WebId` ve `Elle` eklenir. Villa yabancı anahtarının yeniden oluşturulması beklenir.
- Beklenmeyen tablo veya sütun silme, mevcut tabloları yeniden oluşturma ya da fiyat verisi kaybı görürseniz uygulamadan önce `Up` ve snapshot farkını inceleyin. Yeni migration dosyalarını snapshot ile birlikte sürüm kontrolüne ekleyin.

</details>

Hedefi ve bekleyen değişiklikleri doğrulayıp veritabanını yedekledikten sonra güncellemeyi önce test ortamında uygulayın.

```bash
dotnet ef database update
dotnet ef migrations list
```

Önce API’yi, ardından paneli yayınlayın. Eski API, web sayfaları için `EmlakId` alanı boş bırakılan adresleri tanımaz. Geri dönüş planına hem şemayı hem de uygulama sürümünü dahil edin.

**İlk yönetici.** Migration zinciri varsayılan kullanıcı oluşturmaz. `POST /api/Users` için mevcut bir `Admin` oturumu gerekir. Boş kurulumda yetkili bir kurulum işlemiyle ilk `Admin` kaydını [UserService](./Services/UserService.cs) ile aynı BCrypt parola biçiminde oluşturun. Düz metin parola kaydetmeyin. Sonraki kullanıcıları panelden yönetebilirsiniz.

### 4. API’yi başlatın

```bash
dotnet run --launch-profile http
```

[Swagger UI](http://localhost:5007/swagger) ve [OpenAPI belgesi](http://localhost:5007/swagger/v1/swagger.json) geliştirme ortamında sunulur. HTTPS için [launchSettings.json](./Properties/launchSettings.json) içindeki `https` profilini ve `7101` portunu kullanabilirsiniz.

Paneli yerel API’ye bağlarken Next.js yönlendirmesindeki `apiUrl` ve `NEXT_PUBLIC_SIGNALR_URL` için `http://localhost:5007` kullanın. Panelde `NEXT_PUBLIC_API_URL=/api` olarak kalabilir. Varsayılan frontend yönlendirmesinin canlı sunucuya gittiğini unutmayın.

## Katalog

### Fiyat ve müsaitlik

`GET /api/Emlak/advanced-search` tarih aralığı, bölge, kapasite ve özellik filtrelerini fiyat sınırıyla birlikte işler. [AramaFiyatTakvimi](./Services/AramaFiyatTakvimi.cs) giriş gününden başlayıp çıkış gününü dışarıda bırakır. Eksik veya çakışan fiyat dönemlerinde güvenilir bir teklif hesaplanamaz. Fiyat filtresi sayfalama öncesinde uygulanır.

| Sorgu alanı | Hesap |
| --- | --- |
| `Giris`, `Cikis` | Tarihleri `YYYY-MM-DD` biçiminde gönderin. Örneğin 14–20 Temmuz altı gecedir. |
| `FiyatTuru=gecelik` | İndirimler uygulandıktan sonraki **en yüksek gecelik fiyat** karşılaştırılır. |
| `FiyatTuru=toplam` | İndirimli gecelerin toplamına konaklama süresine göre uygulanacak temizlik ücreti eklenir. Hasar depozitosu bu tutara girmez. |
| `MaxFiyat` | Üst sınır dahildir. Sınırı aşan sonuçlar elenir. |

Örneğin beş gecesi 4.000 TL, bir gecesi 5.000 TL olan konaklamaya 1.000 TL temizlik ücreti uygulanırsa gecelik karşılaştırma 5.000 TL, toplam karşılaştırma 26.000 TL üzerinden yapılır.

### Tanımlar, konum ve villa tercihleri

[EmlakTanimController](./Controllers/EmlakTanimController.cs) ortak tanımları ve yer kayıtlarını yönetir. Yeni villada varsayılan ev kuralları ve hizmetler villa tercihleriyle saklanır. Hizmet durumu fiyat hesabındaki temizlik ücretini değiştirmez.

| İşlem | Yöntem ve yol |
| --- | --- |
| Tanımlar ve yerler | `GET /api/emlak-tanim` · `?form=true` ile yer listesi boş döner |
| En yakın aktif yerler | `GET /api/emlak-tanim/mesafeler?lat=36.27&lng=29.41` |
| Grup, tanım veya yer kaydetme | `POST /api/emlak-tanim/grup` · `POST /api/emlak-tanim/tanim` · `POST /api/emlak-tanim/yer` |
| Bağlantı denetimli silme | `DELETE /api/emlak-tanim/{tur}/{id}` |
| Villa yayın durumunu değiştirme | `PATCH /api/Emlak/{id}/yayin-durumu` |

Mesafe her türde en yakın aktif yere kuş uçuşu hesaplanır. Villa koordinatı yoksa mesafe koşulu sağlanmaz. Bölgenin harita merkezi, villanın kendi koordinatının yerine kullanılmaz.

### Fotoğraflar ve S3

[EmlakFotografOptimizer](./Services/EmlakFotografOptimizer.cs) yeni JPEG, PNG ve WebP yüklemelerinde en boy oranını korur. Küçük görselleri büyütmeden uzun kenarı en çok **1.920, 800 ve 256 piksel** olan üç WebP üretir. [S3 servisi](./Services/EmlakFotografS3Service.cs) eski dosyalara erişimi de sürdürür. Mevcut arşivi topluca dönüştürmek gerekmez.

- `GET` ve `POST /api/Emlak/{emlakId}/fotograflar` fotoğraf listesi ve yeni yüklemeler içindir.
- `PATCH /api/Emlak/{emlakId}/fotograflar/{fotografId}/kapak` kapağı değiştirir.
- `PUT /api/Emlak/{emlakId}/fotograflar/siralama` galeri sırasını kaydeder.

## Web ve SEO

### Villa SEO kayıtları

[SeoService](./Services/Seo/SeoService.cs) villa adreslerini ve adres geçmişini yönetir. Villa, kategori, bölge, özel liste, sayfa ve blog adresleri `SeoAdresleri` üzerinde ortak bir benzersizlik kuralına tabidir. Adres değiştiğinde eski yol korunur. İndeksleme kapandığında site haritası seçimi de kapanır.

| İşlem | Yöntem ve yol |
| --- | --- |
| Portföy SEO durumu ve kapaklar | `GET /api/seo` · `POST /api/seo/kapaklar` |
| Form bağlamı ve metin önerisi | `GET /api/seo/baglam?emlakId={id}` · `POST /api/seo/oneri` |
| Sürümlü güncelleme | `POST /api/seo/{id}/uygula` · Güncel `surum` ile `islem` gönderilir. `eksik` boş alanları tamamlar, `yenile` metinleri yeniler, `ac` ve `kapat` indekslemeyi değiştirir. |
| Dışa aktarma | `POST /api/seo/excel` |

### Kategoriler ve özel listeler

[WebEslesme](./Services/WebEslesme.cs) villa formu, kategori ve liste önizlemeleri için seçim kurallarını değerlendirir. Manuel mod elle dahil edilenleri, otomatik mod kurallarla eşleşenleri getirir. Karma mod otomatik seçime dahil ve hariç kararlarını uygular. Boş otomatik filtre hiçbir villa seçmez.

**Örnek** — `kalkan-balayi-villalari` için bölge Kalkan ve alt bölgeleridir. “En az biri” seçildiğinde bu bölgelerdeki bir villanın Balayı Villaları kategorisinde olması veya Balayı özelliğini taşıması yeterlidir. “Tümü” seçildiğinde her ikisi de aranır. Kategoriden çıkarılmış bir villa, özelliği üzerinden özel listeye girebilir.

Kapasite ve oda sınırları dahildir. Havuz tipi ile korunak şartını aynı havuz sağlamalıdır. Kurallar ve mesafe koşulları ayrıca uygulanır. Vitrin önizlemesi aktif kaynakları ve yayındaki villaları kullanır.

### Web yönetimi uçları

[WebController](./Controllers/WebController.cs) altındaki tüm yollar `/api/web` ile başlar. Liste yanıtında `data` kayıtları, `adet` ise kategori, bölge ve özel liste için villa sayılarını taşır.

| Yöntem ve göreli yol | Kullanım |
| --- | --- |
| `GET /katalog` | Bölge, özellik, tanım, işletme, villa, havuz ve sayfa seçenekleri |
| `GET /{tur}` · `POST /{tur}` | İçerik listeleme ve `WebForm` ile kaydetme |
| `DELETE /{tur}/{id}?surum={guid}` | Güncel sürümle silme veya arşivleme |
| `POST /eslesme/{tur}` | `kategori`, `bolge` veya `liste` için kaydetmeden önce villa eşleşmeleri |
| `POST /villa-kategorileri` | Villa formundaki ölçütlerden kategori üyelikleri |
| `POST /vitrin` | Ana sayfa bölümünün kaynak ve sıralama önizlemesi |
| `GET /adresler` | Geçerli ve geçmiş adresler |
| `POST /yonlendir` · `DELETE /yonlendir/{slug}` | `slug` ve `hedef` ile yönlendirme kaydetme veya elle eklenmiş yönlendirmeyi kaldırma |
| `POST /seo-oneri/{tur}` | İçerik için isteğe bağlı yapay zekâ önerisi |
| `POST /yukle` · `POST /gorseller` | `multipart/form-data` içindeki `file` alanıyla en fazla 10 MB görsel yükleme ve en çok 100 anahtar için görüntüleme adresi alma |

`{tur}` için sayfa türleri `kategori`, `bolge`, `liste`, `sayfa` ve `blog` şeklindedir. Tekil ayarlar `ayar`, `menu`, `anasayfa` ve `seo` üzerinden yönetilir. Diğer kayıt türleri `yorum` ve `talep` olarak tanımlıdır.

- **Veri modeli** — [WebKayit](./Models/WebKayit.cs) içerik alanlarını JSON olarak saklar. `WebUyelik` villa seçimlerini `WebId` ve `EmlakId` üzerinden bağlar. Sürüm çakışmasında HTTP 409 alırsanız güncel kaydı okuyup değişikliği tekrar değerlendirin.
- **Adresler** — Bağlı içerikleri kaldırmadan önce liste ve menü bağlantılarını çözün. Arşivlenen sayfanın adresi korunur. Yorum ve talep silme işlemleri kalıcıdır. Elle yönlendirme işlemleri ayrı olarak kaydedilir.
- **Eski içerikler** — Ana sayfa ve beş sabit sayfa ilk kayda kadar eski veriden okunur. Yeni kayıtlar web yönetimi tablolarına yazılır. Eski içerik uçları bu sürümleri yayınlamaz. SSS mevcut tablo ve API üzerinden devam eder.
- **Site görselleri** — S3 rolüne `emlaklar/site/v1/` altında okuma ve yazma izni verin. Görsel seçildiğinde yükleme başlar. Formdan vazgeçilirse yüklenen dosya S3’te kalır. Otomatik temizlik işi yoktur.

> [!IMPORTANT]
> Panel yönlendirme, site haritası, analiz ve ödeme tercihlerini kaydeder. Gerçek HTTP 301 yanıtları, sitemap üretimi, analiz betiklerinin çalışması, ziyaretçi formu ve tahsilat müşteri sitesi aşamasına aittir. İletişim talepleri bu sürümde elle açılır.

## Entegrasyonlar

### Panel ile sunucu arasındaki görev dağılımı

Panel kaydı bulunmadığında NES, yapay zekâ, Netgsm ve Meta servisleri başlangıç değerlerini sunucu yapılandırmasından okuyabilir. İlk kayıttan sonra ilgili profil veritabanından gelir. Eski ortam değişkenlerini temizlemeden önce **kaydet → yeniden aç → bağlantıyı kontrol et** adımlarını tamamlayın.

| Panel bölümü | Panelden yönetilenler | Sunucuda kalanlar |
| --- | --- | --- |
| **Yapay Zekâ Ayarları** | OpenAI ve Drive anahtarları, model seçimleri, tarayıcı ayarları, izinli sohbetler, canlı yanıt, fiyat ve bütçe | `YapayZeka__YoneticiId`, `PLAYWRIGHT_BROWSERS_PATH` ve varsa Drive servis hesabı |
| **Faturalar → NES ayarları** | Test ve canlı profilleri, API anahtarları, satıcı, seriler, gönderici etiketi, KDV, gelen belgeler ve durum takibi | `Nes__YoneticiId` ve `Nes__Canli__MaliOnay` |
| **SMS Ayarları → Netgsm Bağlantısı** | Test kullanıcı adı ve parolası, canlı API anahtarı, gönderici başlıkları ve bağlantı durumu | `Netgsm__YoneticiId` ve `Netgsm__ProductionAllowed` |
| **Ayarlar → Entegrasyonlar → Meta** | Ortak uygulama bilgileri, Graph sürümü, kanal ayarları, webhook doğrulama değerleri ve manuel WhatsApp bağlantısı | `Meta__YoneticiId` ve kalıcı Data Protection anahtarları |

Her `YoneticiId` için ilgili `Admin` kullanıcısının sayısal kimliğini kullanın. Kimliği giriş yaptıktan sonra `GET /api/auth/me` ile doğrulayın. Bu kimlikler paneldeki hassas yönetim ekranları için ek yetki kontrolüdür. Modül yöneticisinin kimliği eşleşmediğinde API 403 döndürür.

### Villa analizi ve satış asistanı

- [Villa otomasyonu](./Services/VillaOtomasyon) ilan HTML’ini okur. Dinamik içerik açıksa Playwright üzerinden ek veriler toplar. Bilgi, fiyat ve takvim ayrı model çağrıları üretebilir. Fiyat ve bloke aktarımında önce önizlemeyi inceleyin.
- Google Drive için panelde API anahtarı tanımlanabilir. Servis hesabı kullanılan kurulumlarda `VillaOtomasyon__Drive__ServiceAccountEmail` ve `VillaOtomasyon__Drive__PrivateKey` sunucuda tutulur.
- [Satış asistanı](./Services/AiSatis) WhatsApp ve Instagram için kapalı, öneri veya otomatik modda çalışır. Canlı gönderim için servis, kanal, sohbet kapsamı ve gönderim izni birlikte değerlendirilir. Deneme sohbeti Meta’ya mesaj göndermez. Model çağrısı maliyete dahil olabilir.
- [Kullanım sayacı](./Services/YapayZeka/AiSayac.cs) günlük ve aylık kullanımda Türkiye saatini esas alır. Model, işlem, durum, token sayıları ve fiyatları saklar. Mesaj gövdesi ve API anahtarı kullanım kaydına yazılmaz.
- [SEO önerileri](./Services/Seo/SeoAi.cs) villa ve web içeriklerinde aynı SEO modelini kullanır. Ücretli çağrılar `VillaSeo` ve `WebSeo` kaynaklarıyla izlenir. Kategori eşlemesi ve mesafe hesabı model çağrısı gerektirmez.

**Maliyet hesabı.** Bir milyon token başına USD fiyatlarıyla hesaplanan tahmini tutar aşağıdaki formülü kullanır.

```text
((giriş − önbellekli giriş) × giriş fiyatı
 + önbellekli giriş × önbellek fiyatı
 + çıkış × çıkış fiyatı) / 1.000.000
```

İlan analizi, satış asistanı ve SEO önerileri aylık bütçeyi paylaşır. Otomatik durdurma başlangıçta kapalıdır. Açıldığında her istek başlamadan önce bir tutar ayrılır. Ölçüm geldiğinde ayrılan pay çözülür. Belirsiz istekler o ayın kullanılabilir bütçesini azaltabilir. Fiyatı bilinmeyen model otomatik durdurma açıkken yeni çağrıyı engelleyebilir. Sınıra takılan satış görüşmelerini Operasyon Merkezi’nde kontrol edin.

### NES ve Netgsm

**NES.** [Fatura servisi](./Services/Fatura) e-Fatura ve e-Arşiv için UBL-TR oluşturur. Onaylı veya tamamlanmış bir rezervasyonda pozitif KDV dahil komisyonu kullanır. Bağımsız hizmet taslağında rezervasyon zorunlu değildir. Alıcı sorgusu, taslak, önizleme, gönderim ve durum takibi ayrı işlemlerdir. Canlı gönderim için panelde etkin profil, anahtar ve gönderim iznine ek olarak sunucuda `Nes__Canli__MaliOnay=true` gerekir.

> [!IMPORTANT]
> İletim sonucu belirsizse mevcut belgenin ETTN’si ve numarasıyla durumunu doğrulayın. Aynı işlemi yeniden göndermeyin. Paylaşımlı test hesabında başka bir kullanıcıya ait belgeye yanıt vermeyin.

**Netgsm.** [SMS otomasyonu](./Services/SmsAutomationService.cs) onay, iptal ve giriş/çıkış hatırlatmalarını kuyruğa alır. [Netgsm profili](./Services/NetgsmPanel.cs) bekleyen kayıtların ortamını ve ayar sürümünü gönderimden önce kontrol eder. Canlı gönderim için bağlı canlı profil, geçerli başlık ve anahtar, panel izni ve `Netgsm__ProductionAllowed=true` birlikte gerekir. İlk doğrulamayı Sandbox ile yapın.

### WhatsApp ve Instagram

[MetaPanel](./Services/MetaPanel.cs) ortak App ID, App Secret ve Graph API sürümünü yönetir. İlk kayıt öncesinde eski ortam ayarları kullanılabilir. Kayıttan sonra korumalı bilgilerin açılabilmesi için Data Protection anahtar dizini dağıtımlar arasında korunmalıdır.

| Kanal | Yapılandırma kimliğinin eski kaynağı | Hesap bağlantısı |
| --- | --- | --- |
| Instagram | `MetaOAuth__ConfigId` | `GET /api/instagram/oauth/start` → `GET /api/instagram/oauth/callback` → panel |
| WhatsApp | `WhatsAppOAuth__ConfigId` | `GET /api/whatsapp/oauth/start` → `POST /api/whatsapp/oauth/complete` veya manuel Phone Number ID ve erişim belirteci |

Instagram OAuth dönüş adresini ve panel dönüş adresini ayrı tutun. WhatsApp bağlantısı istemcide tamamlanır. Webhook adresleri `/api/instagram/webhook` ve `/api/whatsapp/webhook` yollarıdır. Her kanalın doğrulama değerini kendi aboneliğiyle eşleştirin.

`GET` ve `PUT /api/entegrasyonlar/meta` yapılandırmayı okur ve kaydeder. `POST /api/entegrasyonlar/meta/whatsapp-kontrol` WhatsApp bağlantısını kontrol eder. Bu işlemler `Admin` rolü ve eşleşen `Meta__YoneticiId` gerektirir.

## API

### Oturum ve gerçek zamanlı olaylar

[Program.cs](./Program.cs) varsayılan yetkilendirme politikasıyla kimliği doğrulanmış kullanıcı ister. Anonim erişim tanımlı giriş, paylaşım, webhook ve OAuth dönüş uçları kendi akışlarını kullanır. `/api/web/*` oturum açmış panel kullanıcılarına açıktır. Hassas entegrasyon ayarlarında ek yönetici denetimi uygulanır.

[AuthController](./Controllers/AuthController.cs) girişte erişim belirteci ve `HttpOnly` yenileme çerezi üretir. [JwtService](./Services/JwtService.cs) erişim belirtecine 30 dakika süre verir. `rt` çerezi `/api/auth` yoluyla sınırlıdır ve 30 günlük yenileme süresi kullanır. Geliştirme dışındaki ortamlarda `Secure` açıktır.

- `POST /api/auth/login` ile oturum açın. Korumalı isteklere `Authorization: Bearer <accessToken>` ekleyin.
- `GET /api/auth/me` ile kullanıcıyı doğrulayın. `POST /api/auth/refresh` ve `POST /api/auth/logout` çağrılarında yenileme çerezini iletin.
- Operasyon Merkezi [OperationsHub](./Hubs/OperationsHub.cs) üzerinden `/hubs/operations` yoluna bağlanır. Panel `WhatsAppChanged`, `InstagramChanged` ve `AiSatisChanged` olaylarını dinler. Proxy üzerinden WebSocket trafiğinin bu yola ulaşması gerekir.

### Sık kullanılan uçlar

Tam istek modelleri ve yanıtlar için geliştirme ortamındaki [Swagger UI](http://localhost:5007/swagger) sayfasını kullanın.

| İşlem | Yöntem ve yol |
| --- | --- |
| Portföy kontrolü | `GET /api/portfoy/saglik` |
| Excel içe aktarımı | `POST /api/portfoy/import/onizleme` → `POST /api/portfoy/import/onayla` |
| Müsaitlik ve takvim | `GET /api/Rezervasyon/musaitlik` · `GET /api/Rezervasyon/takvim` |
| Rezervasyon durumu | `PATCH /api/Rezervasyon/{id}/durum` |
| Paylaşılabilir teklif | `POST /api/EmlakPaylasim` · `GET /api/EmlakPaylasim/public/{token}` |
| iCal eşitleme | `POST /api/EmlakIcal/{baglantiId}/sync` |
| İlan analizi ve Drive önizlemesi | `POST /api/villa-otomasyon/web/analiz` · `POST /api/villa-otomasyon/drive/onizleme` |
| Yapay zekâ yapılandırması | `GET /api/yapay-zeka` · `PUT /api/yapay-zeka` |
| Satış asistanı | `POST /api/ai-satis/test` · `GET /api/ai-satis/ozet` |
| Kullanım ve bütçe | `GET /api/yapay-zeka/kullanim?ay=2026-12` · `PUT /api/yapay-zeka/kullanim/butce` |
| SMS ve Netgsm | `GET /api/sms-ayarlari/gonderimler` · `POST /api/sms-ayarlari/netgsm/kontrol` |
| NES profili ve alıcı | `GET /api/fatura/yonetim` · `POST /api/fatura/mukellef-sorgula` |
| Giden belge | `POST /api/fatura/taslak` → `POST /api/fatura/{id}/onizle` → `POST /api/fatura/{id}/gonder` |
| Takip ve indirme | `POST /api/fatura/{id}/durum` · `GET /api/fatura/{id}/pdf` · `GET /api/fatura/{id}/xml` |
| Gelen belgeler | `GET /api/fatura/gelen` · `POST /api/fatura/gelen/{ettn}/yanit` |
| Raporlama | `POST /api/Rapor/olustur` · `GET /api/Rapor/{id}/excel` |

## Mimari

| Konum | Sorumluluk |
| --- | --- |
| [Program.cs](./Program.cs) | Bağımlılıklar, kimlik doğrulama, CORS, istek sınırları, MySQL ve SignalR |
| [Controllers](./Controllers) ve [Dtos](./Dtos) | HTTP sözleşmeleri, doğrulama ve yetkilendirme |
| [Services](./Services) | İş kuralları, sağlayıcı istemcileri, zamanlanmış görevler ve kuyruklar |
| [Repositories](./Repositories), [Models](./Models) ve [Data](./Data) | Kalıcı veriler, ilişkiler, sorgular ve EF Core yapılandırması |
| [Services/YapayZeka](./Services/YapayZeka) ve [Services/AiSatis](./Services/AiSatis) | Model yapılandırması, ölçüm, konuşma durumu ve satış akışı |
| [Services/VillaOtomasyon](./Services/VillaOtomasyon) | Güvenli web erişimi, Playwright, ilan ayrıştırma ve Google Drive |
| [Services/Fatura](./Services/Fatura) | NES istemcisi, UBL-TR, gönderim ve durum takibi |
| [EmlakTanimService](./Services/EmlakTanimService.cs) | Ortak tanımlar, villa tercihleri ve mesafe hesapları |
| [Services/Seo](./Services/Seo) | Villa adresleri, geçmiş bağlantılar ve SEO önerileri |
| [WebService](./Services/WebService.cs) ve [WebEslesme](./Services/WebEslesme.cs) | Web içerikleri, üyelikler, filtreler ve vitrin hazırlığı |
| [MetaPanel](./Services/MetaPanel.cs) | Ortak uygulama ayarları ve kanal profilleri |

### Arka plan işleri

| Servis | Görev |
| --- | --- |
| `IcalSyncWorker` | Eşitleme zamanı gelen etkin iCal bağlantılarını kontrol eder. |
| `SmsReminderWorker` ve `SmsDispatchWorker` | Hatırlatmaları kuyruğa alır ve gönderilmeye uygun SMS’leri işler. |
| `SatisWorker` | Bekleyen mesaj görevlerini kanal ve sohbet ayarlarına göre işler. |
| `VillaDriveAktarWorker` | Seçilen Drive dosyalarını villanın galerisine aktarır. |
| `FaturaDurumWorker` | NES bağlantısı ve durum takibi açıkken işlemdeki belgeleri günceller. |
| `SeoInitializer` | Başlangıçta eksik villa adreslerini tamamlar. Hazırlık başarısız olursa yeniden dener. |

## EC2

### Playwright ve ilan analizi

Dinamik sayfa okuması için .NET paketinin sağladığı Node çalıştırıcısı ve Chromium gerekir. Linux sunucuda tarayıcıların kurulduğu dizin ile API servisindeki `PLAYWRIGHT_BROWSERS_PATH` aynı olmalıdır. Örneğin sistem bağımlılıkları hazır bir makinede PowerShell Core ile, tarayıcı dizinine yazabilen servis kullanıcısı olarak şu komutları çalıştırabilirsiniz.

```bash
export PLAYWRIGHT_BROWSERS_PATH=/opt/nastaria-playwright
dotnet build -c Release
pwsh ./bin/Release/net8.0/playwright.ps1 install chromium
```

Servis yapılandırmasına da aynı dizini ekleyin. Dağıtım paketindeki `.playwright/node/linux-x64/node` dosyası tarayıcı kurulumundan ayrıdır. Yalnızca Chromium’u tekrar kurmak bu dosyanın çalıştırma iznini düzeltmez.

### GitHub Actions ile yayınlama

[Deploy Backend](./.github/workflows/deploy.yml) elle tetiklenir. Ubuntu üzerinde `linux-x64` hedefi için Release çıktısı üretir. .NET çalışma zamanı EC2’de kurulu olmalıdır. Üretim runner’ı paketi indirir ve sunucudaki `/usr/local/sbin/deploy-api-kiralama` betiğini çağırır. Veritabanı migration’larını yayın planında ayrıca yönetin.

**Node izni** — İş akışı gizli dosyaları pakete dahil eder. `Download artifact` ile `Deploy to EC2` arasındaki `Playwright Node Permission` adımı `chmod +x ./publish/.playwright/node/linux-x64/node` çalıştırır. Aynı adımı tekrar eklemek gerekmez.

`cp -a` ile hazırlanan paketin izinlerini son kopyalama betiği de korumalıdır. Betik izinleri yeniden ayarlıyorsa servis başlatılmadan önce hedefteki Node dosyasının iznini düzeltin. API servis hesabıyla, yayımlanmış uygulamanın kök dizininde kontrol edin.

```bash
stat -c '%a %n' .playwright/node/linux-x64/node
./.playwright/node/linux-x64/node --version
```

## Kontroller

Yerel API çalışırken aşağıdaki komutlar veri yazmadan erişimi sınar.

```bash
curl -fsS -o /dev/null -w 'Swagger HTTP %{http_code}\n' http://localhost:5007/swagger/v1/swagger.json
curl -sS -o /dev/null -w 'Oturumsuz istek HTTP %{http_code}\n' http://localhost:5007/api/auth/me
curl -sS -o /dev/null -w 'Web kataloğu HTTP %{http_code}\n' http://localhost:5007/api/web/katalog
```

Geliştirme ortamında sırasıyla **200**, **401** ve **401** beklenir. Yetkili bir test oturumunun erişim belirteci `TOKEN` değişkenindeyse aşağıdaki salt okunur kontrol kategori kayıtlarının sayısını ve villa adetlerini gösterir.

```bash
curl -fsS http://localhost:5007/api/web/kategori \
  -H "Authorization: Bearer $TOKEN" |
  jq '{kategoriSayisi: (.data | length), villaAdetleri: .adet}'
```

Test portföyünde bir kategori seçin. Eşleşen villa sayısını panelle karşılaştırın. Özel listenin vitrin önizlemesini kontrol ederken yalnız yayındaki villaların gösterildiğini hesaba katın. Belge veya mesaj göndermeden önce sağlayıcıların test profillerini doğrulayın.

| Belirti | İlk kontrol |
| --- | --- |
| Giriş veya yenileme reddediliyor | Tarayıcının origin değerini, CORS listesini, `Auth__AllowedOrigins__0` ayarını ve `rt` çerezinin yolunu kontrol edin. |
| Yönetici ekranı 403 döndürüyor | `Admin` rolü ile ilgili modülün `YoneticiId` değerini karşılaştırın. |
| İlan analizi sırasında `Win32Exception` | Node dosyasını servis kullanıcısıyla çalıştırın. İzinler doğruysa dosya yolunu, mimariyi ve dosya sisteminin `noexec` seçeneğini inceleyin. |
| Kullanım ekranında tablo hatası | EF ve çalışan API’nin hedeflerini karşılaştırın. `AiButce` tablosunda `Id=1` kaydını ve `AiKullanimlar` tablosunu doğrulayın. |
| Kayıtlı anahtar açılamıyor | Data Protection dizinini, uygulama adını ve servis kullanıcısının erişimini kontrol edin. Mevcut anahtarları silmeyin. |
| Mesajlar yalnızca sayfa yenilenince geliyor | SignalR kök adresini, proxy ayarlarını ve `/hubs/operations` bağlantısını kontrol edin. |
| SEO adresleri hazırlanamıyor | `SeoInitializer` kayıtlarını, `SeoAdresleri` şemasını ve son migration’ı kontrol edin. |
| Web kaydı 409 döndürüyor | Son `surum` değerini, adresin daha önce kullanılıp kullanılmadığını ve bağlı içerikleri inceleyin. |
| Liste ile vitrin sayısı farklı | Kaynağın aktifliğini, villa yayın durumunu, manuel istisnaları ve bölüm limitini karşılaştırın. |

<p align="center"><a href="#kurulum">↑ Kuruluma dön</a></p>
