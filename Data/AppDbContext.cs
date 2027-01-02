
using api_kiralama.Models;
using Microsoft.EntityFrameworkCore;
using WhatsAppStarter.Data;

namespace api_kiralama.Data;

public class AppDbContext:DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options):base(options){}
    public DbSet<RezervasyonTalebi> RezervasyonTalepleri => Set<RezervasyonTalebi>();
    public DbSet<User> Users { get; set; }
    public DbSet<RefreshToken> RefreshTokens { get; set; }
    public DbSet<Emlak> Emlaklar { get; set; }
    public DbSet<EmlakOzellik> EmlakOzellikleri { get; set; }
    public DbSet<EmlakSahibi> EmlakSahipleri { get; set; }
    public DbSet<Bolge> Bolgeler { get; set; }
    public DbSet<EmlakFiyat> EmlakFiyatlari { get; set; }
    public DbSet<EmlakBlokeTarih> EmlakBlokeTarihler { get; set; }
    public DbSet<Rezervasyon> Rezervasyonlar { get; set; }
    public DbSet<IsletmeAyarlari> IsletmeAyarlari { get; set; }
    public DbSet<EmlakFotograf> EmlakFotograflari { get; set; }

    public DbSet<SayfaIcerigi> SayfaIcerikleri { get; set; }

    public DbSet<SikcaSorulanSoru> SikcaSorulanSorular { get; set; }

    public DbSet<BankaHesabi> BankaHesaplari { get; set; }

    public DbSet<AnasayfaBolum> AnasayfaBolumler { get; set; }
    public DbSet<AnasayfaBolumEmlak> AnasayfaBolumEmlaklar { get; set; }
    
    public DbSet<EmlakPaylasim> EmlakPaylasimlar =>
        Set<EmlakPaylasim>();

    public DbSet<EmlakPaylasimItem> EmlakPaylasimItems =>
        Set<EmlakPaylasimItem>();
    
    public DbSet<MetaAyar> MetaAyarlari => Set<MetaAyar>();
    public DbSet<WhatsAppAccount> WhatsAppAccounts => Set<WhatsAppAccount>();
    public DbSet<WhatsAppConversation> WhatsAppConversations => Set<WhatsAppConversation>();
    public DbSet<WhatsAppMessage> WhatsAppMessages => Set<WhatsAppMessage>();
    
    public DbSet<InstagramAccount> InstagramAccounts => Set<InstagramAccount>();
    public DbSet<InstagramConversation> InstagramConversations => Set<InstagramConversation>();
    public DbSet<InstagramMessage> InstagramMessages => Set<InstagramMessage>();
    public DbSet<InstagramOAuthState> InstagramOAuthStates
        => Set<InstagramOAuthState>();
    public DbSet<WhatsAppOAuthState> WhatsAppOAuthStates
        => Set<WhatsAppOAuthState>();
    
    public DbSet<Gider> Giderler { get; set; }
    public DbSet<SabitGider> SabitGiderler { get; set; }
    public DbSet<SabitGiderTutarGecmisi> SabitGiderTutarGecmisleri
    { get; set; }
    
    public DbSet<EmlakIndirim> EmlakIndirimleri
        => Set<EmlakIndirim>();
    
    public DbSet<EmlakIcalBaglanti> EmlakIcalBaglantilar
        => Set<EmlakIcalBaglanti>();

    public DbSet<EmlakIcalEtkinlik> EmlakIcalEtkinlikler
        => Set<EmlakIcalEtkinlik>();
    
    public DbSet<OlusturulanRapor> OlusturulanRaporlar
        => Set<OlusturulanRapor>();
    
    
    public DbSet<SmsAyarlari> SmsAyarlari => Set<SmsAyarlari>();
    public DbSet<SmsGonderim> SmsGonderimler => Set<SmsGonderim>();
    public DbSet<NetgsmAyar> NetgsmAyarlari => Set<NetgsmAyar>();



    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<RezervasyonTalebi>().HasOne<Emlak>().WithMany()
            .HasForeignKey(t => t.EmlakId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<RezervasyonTalebi>().HasOne<Rezervasyon>().WithMany()
            .HasForeignKey(t => t.RezervasyonId).OnDelete(DeleteBehavior.SetNull);

        EmlakTanim.Configure(modelBuilder);
        modelBuilder.Entity<EmlakSeo>().ToTable("EmlakSeo").HasIndex(x=>x.Slug).IsUnique();
        modelBuilder.Entity<Emlak>().HasOne(e=>e.SeoKaydi).WithOne()
            .HasForeignKey<EmlakSeo>(s=>s.EmlakId);
        modelBuilder.Entity<SeoAdres>().ToTable("SeoAdresleri");
        modelBuilder.Entity<EmlakSeo>().HasMany(s=>s.Adresler).WithOne().HasForeignKey(a=>a.EmlakId)
            .HasConstraintName("FK_SeoAdresleri_VillaSeo").OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WebKayit>().ToTable("WebKayitlari").HasMany(w=>w.Adresler)
            .WithOne().HasForeignKey(a=>a.WebId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<WebKayit>().HasOne<Bolge>().WithMany().HasForeignKey(w=>w.BolgeId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<WebKayit>().HasMany(w=>w.Uyeler).WithOne().HasForeignKey(x=>x.WebId);
        modelBuilder.Entity<Emlak>().HasMany(v=>v.WebUyelikler).WithOne().HasForeignKey(x=>x.EmlakId);
        modelBuilder.Entity<EmlakSeo>().HasOne<EmlakFotograf>().WithMany()
            .HasForeignKey(x=>x.OgFotografId).OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<AiButce>().ToTable("AiButce").HasData(new AiButce { Id = 1 });
        modelBuilder.Entity<AiKullanim>().ToTable("AiKullanimlar");
        api_kiralama.Services.Fatura.FaturaModel.Kur(modelBuilder);
        modelBuilder.Entity<api_kiralama.Services.Fatura.NesPanelKaydi>().ToTable("NesAyarlari");
        modelBuilder.Entity<api_kiralama.Services.Fatura.NesProfilKaydi>().ToTable("NesOrtamAyarlari");
        modelBuilder.Entity<api_kiralama.Services.YapayZeka.AiPanelKaydi>().ToTable("YapayZekaAyarlari");
        modelBuilder.Entity<AiSatisAyar>().ToTable("AiSatisAyarlari");
        modelBuilder.Entity<AiGorev>().ToTable("AiGorevler");
        modelBuilder.Entity<AiSohbet>().ToTable("AiSohbetler");


        modelBuilder.Entity<EmlakOzellik>()
            .Property(o => o.OzellikAdi)
            .HasMaxLength(150);

        modelBuilder.Entity<EmlakOzellik>()
            .HasIndex(o => new { o.OzellikAdi, o.Kategori })
            .IsUnique();

        modelBuilder.Entity<Emlak>()
            .HasMany(e => e.EmlakOzellikleri)
            .WithMany(o => o.Emlaklar)
            .UsingEntity(j => j.ToTable("EmlakOzellikIliskileri"));

        // Emlak - Öne çıkan özellikler
        modelBuilder.Entity<Emlak>()
            .HasMany(e => e.OneCıkanOzellikler)
            .WithMany()
            .UsingEntity(j => j.ToTable("EmlakOneCikanOzellikIliskileri"));

        modelBuilder.Entity<Emlak>()
            .HasOne<EmlakSahibi>()
            .WithMany(s => s.Emlaklar)
            .HasForeignKey(e => e.EmlakSahibiId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);
        // Bölge -> Alt Bölge
        modelBuilder.Entity<Bolge>()
            .HasOne<Bolge>()
            .WithMany()
            .HasForeignKey(b => b.ParentBolgeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Emlak -> Bölge
        modelBuilder.Entity<Emlak>()
            .HasOne<Bolge>()
            .WithMany()
            .HasForeignKey(e => e.BolgeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Bolge>()
            .HasIndex(b => b.ParentBolgeId);

        modelBuilder.Entity<Emlak>()
            .OwnsMany(e => e.HavuzBilgileri, builder =>
            {
                builder.ToTable("EmlakHavuzBilgileri");
            });

        modelBuilder.Entity<EmlakFiyat>()
            .Property(f => f.GecelikFiyat)
            .HasPrecision(18, 2);

        modelBuilder.Entity<Rezervasyon>()
            .Property(r => r.ToplamFiyat)
            .HasPrecision(18, 2);

        modelBuilder.Entity<Rezervasyon>(entity =>
        {
            entity.HasIndex(r => new
            {
                r.CreatedAt,
                r.Id
            });

            entity.HasIndex(r => new
            {
                r.Durum,
                r.GirisTarihi
            });

            entity.HasIndex(r => r.EmlakId);
        });

        modelBuilder.Entity<EmlakFiyat>()
            .HasOne<Emlak>()
            .WithMany()
            .HasForeignKey(f => f.EmlakId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Rezervasyon>()
            .HasOne<Emlak>()
            .WithMany()
            .HasForeignKey(r => r.EmlakId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<EmlakBlokeTarih>()
            .HasOne<Emlak>()
            .WithMany()
            .HasForeignKey(b => b.EmlakId)
            .OnDelete(DeleteBehavior.Restrict);


        modelBuilder.Entity<EmlakBlokeTarih>()
            .HasOne<Rezervasyon>()
            .WithMany()
            .HasForeignKey(x => x.RezervasyonId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<EmlakBlokeTarih>()
            .HasIndex(x => x.RezervasyonId)
            .IsUnique();

        modelBuilder.Entity<IsletmeAyarlari>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.IsletmeAdi)
                .HasMaxLength(200)
                .IsRequired();

            entity.Property(x => x.YetkiliKisi)
                .HasMaxLength(150);

            entity.Property(x => x.Email)
                .HasMaxLength(200);

            entity.Property(x => x.LogoUrl)
                .HasMaxLength(255);

            entity.Property(x => x.TursabBelgeUrl)
                .HasMaxLength(255);

            entity.Property(x => x.TursabBelgeNo)
                .HasMaxLength(100);
        });

        modelBuilder.Entity<EmlakFotograf>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.DosyaYolu)
                .IsRequired()
                .HasMaxLength(500);

            entity.HasIndex(x => x.EmlakId);

            entity.HasIndex(x => new { x.EmlakId, x.Sira });

            entity.HasOne<Emlak>()
                .WithMany()
                .HasForeignKey(x => x.EmlakId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Property<int?>("KapakEmlakId")
                .HasComputedColumnSql(
                    "CASE WHEN `KapakMi` = 1 THEN `EmlakId` ELSE NULL END",
                    stored: false
                );

            entity.HasIndex("KapakEmlakId")
                .IsUnique();

        });


        modelBuilder.Entity<SayfaIcerigi>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Slug)
                .HasMaxLength(100)
                .IsRequired();

            entity.HasIndex(x => x.Slug)
                .IsUnique();

            entity.Property(x => x.Baslik)
                .HasMaxLength(200)
                .IsRequired();

            entity.Property(x => x.IcerikHtml)
                .HasColumnType("longtext")
                .IsRequired();
        });

        modelBuilder.Entity<SikcaSorulanSoru>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Soru)
                .HasMaxLength(500)
                .IsRequired();

            entity.Property(x => x.CevapHtml)
                .HasColumnType("longtext")
                .IsRequired();

            entity.HasIndex(x => x.Sira);
        });

        modelBuilder.Entity<BankaHesabi>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.BankaAdi)
                .HasMaxLength(150)
                .IsRequired();

            entity.Property(x => x.HesapSahibi)
                .HasMaxLength(200)
                .IsRequired();

            entity.Property(x => x.Iban)
                .HasMaxLength(34)
                .IsRequired();

            entity.Property(x => x.SubeAdi)
                .HasMaxLength(150);

            entity.Property(x => x.ParaBirimi)
                .HasMaxLength(3)
                .IsRequired();

            entity.Property(x => x.LogoUrl)
                .HasMaxLength(500);

            entity.HasIndex(x => x.Sira);
        });

        modelBuilder.Entity<Emlak>(entity =>
        {
            entity.Property(e => e.Açıklama)
                .HasColumnType("longtext");

            entity.Property(e => e.GenelBilgiler)
                .HasColumnType("longtext");
        });

        modelBuilder.Entity<Emlak>(entity =>
        {
            entity.Property(e => e.GirisSaati)
                .HasColumnType("time(0)");

            entity.Property(e => e.CikisSaati)
                .HasColumnType("time(0)");

            entity.Property(e => e.HasarDepozitosu)
                .HasPrecision(18, 2);

            entity.Property(e => e.TemizlikUcreti)
                .HasPrecision(18, 2);

            entity.Property(e => e.MinimumKonaklamaSuresi)
                .HasDefaultValue(1);
            entity.Property(e => e.MinimumKonaklamaTemizlik)
                .HasDefaultValue(0);
        });

        modelBuilder.Entity<Rezervasyon>(entity =>
        {
            entity.Property(r => r.TemizlikUcreti)
                .HasPrecision(18, 2);

            entity.Property(r => r.HasarDepozitosu)
                .HasPrecision(18, 2);
        });

        modelBuilder.Entity<AnasayfaBolum>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Baslik)
                .HasMaxLength(150)
                .IsRequired();

            entity.Property(x => x.Slug)
                .HasMaxLength(150)
                .IsRequired();

            entity.HasIndex(x => x.Slug)
                .IsUnique();

            entity.Property(x => x.Aciklama)
                .HasMaxLength(500);

            entity.Property(x => x.GosterimTipi)
                .HasConversion<int>();

            entity.Property(x => x.SecimTipi)
                .HasConversion<int>();

            entity.Property(x => x.Aktif)
                .HasDefaultValue(true);

            entity.Property(x => x.MaksimumVillaSayisi)
                .HasDefaultValue(10);
        });

        modelBuilder.Entity<AnasayfaBolumEmlak>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.HasIndex(x => new
            {
                x.AnasayfaBolumId,
                x.EmlakId
            }).IsUnique();

            entity.HasOne(x => x.AnasayfaBolum)
                .WithMany(x => x.Emlaklar)
                .HasForeignKey(x => x.AnasayfaBolumId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<Emlak>()
                .WithMany()
                .HasForeignKey(x => x.EmlakId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Emlak>(entity =>
        {
            entity.Property(e => e.Yayinda)
                .HasDefaultValue(false);

            entity.Property(e => e.OtoparkSayisi)
                .HasDefaultValue(0);

            entity.Property(e => e.BelgeNo)
                .HasMaxLength(100);
        });

        modelBuilder.Entity<EmlakOzellik>()
            .Property(x => x.LogoUrl)
            .HasMaxLength(500);
        
        modelBuilder.Entity<EmlakPaylasim>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.HasIndex(x => x.TokenHash).IsUnique();

            entity.Property(x => x.TokenHash)
                .HasMaxLength(64)
                .IsRequired();

            entity.Property(x => x.Baslik)
                .HasMaxLength(150);

            entity.HasMany(x => x.Items)
                .WithOne(x => x.EmlakPaylasim)
                .HasForeignKey(x => x.EmlakPaylasimId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmlakPaylasimItem>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.HasIndex(x => new
            {
                x.EmlakPaylasimId,
                x.EmlakId
            }).IsUnique();

            entity.HasOne(x => x.Emlak)
                .WithMany()
                .HasForeignKey(x => x.EmlakId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        
        modelBuilder.Entity<IsletmeAyarlari>()
            .Property(x => x.OnOdemeOrani)
            .HasPrecision(5, 2);

        modelBuilder.Entity<Emlak>()
            .Property(x => x.KomisyonOrani)
            .HasPrecision(5, 2);

        modelBuilder.Entity<Rezervasyon>()
            .Property(x => x.OnOdemeTutari)
            .HasPrecision(18, 2);

        modelBuilder.Entity<Rezervasyon>()
            .Property(x => x.KomisyonTutari)
            .HasPrecision(18, 2);
        
        
        modelBuilder.Entity<Gider>(entity =>
        {
            entity.ToTable("Giderler");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Ad)
                .IsRequired()
                .HasMaxLength(200);

            entity.Property(x => x.Kategori)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(x => x.Aciklama)
                .HasMaxLength(1000);

            entity.Property(x => x.Tutar)
                .HasPrecision(18, 2);

            entity.HasIndex(x => x.Tarih);

            entity.HasOne(x => x.Emlak)
                .WithMany()
                .HasForeignKey(x => x.EmlakId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SabitGider>(entity =>
        {
            entity.ToTable("SabitGiderler");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Ad)
                .IsRequired()
                .HasMaxLength(200);

            entity.Property(x => x.Kategori)
                .IsRequired()
                .HasMaxLength(100);

            entity.Property(x => x.Aciklama)
                .HasMaxLength(1000);

            entity.HasIndex(x => new
            {
                x.BaslangicAyi,
                x.BitisAyi
            });
        });

        modelBuilder.Entity<SabitGiderTutarGecmisi>(entity =>
        {
            entity.ToTable("SabitGiderTutarGecmisleri");

            entity.HasKey(x => x.Id);

            entity.Property(x => x.Tutar)
                .HasPrecision(18, 2);

            entity.HasOne(x => x.SabitGider)
                .WithMany(x => x.TutarGecmisi)
                .HasForeignKey(x => x.SabitGiderId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(x => new
            {
                x.SabitGiderId,
                x.GecerlilikAyi
            }).IsUnique();
        });
        
        modelBuilder.Entity<EmlakIcalBaglanti>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.Ad)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(x => x.IcalUrl)
                .HasMaxLength(2048)
                .IsRequired();

            entity.Property(x => x.SonHata)
                .HasMaxLength(1000);

            entity.Property(x => x.BekleyenSilmeImzasi)
                .HasMaxLength(64);

            entity.HasIndex(x => x.EmlakId);

            entity.HasOne<Emlak>()
                .WithMany()
                .HasForeignKey(x => x.EmlakId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmlakIcalEtkinlik>(entity =>
        {
            entity.HasKey(x => x.Id);

            entity.Property(x => x.ExternalUid)
                .HasMaxLength(512)
                .IsRequired();

            entity.HasIndex(x => new
            {
                x.IcalBaglantiId,
                x.ExternalUid
            }).IsUnique();

            entity.HasOne<EmlakIcalBaglanti>()
                .WithMany()
                .HasForeignKey(x => x.IcalBaglantiId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EmlakBlokeTarih>(entity =>
        {
            entity.HasIndex(x => x.IcalEtkinlikId)
                .IsUnique();

            entity.HasOne<EmlakIcalEtkinlik>()
                .WithOne()
                .HasForeignKey<EmlakBlokeTarih>(
                    x => x.IcalEtkinlikId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        
        modelBuilder.Entity<OlusturulanRapor>(entity =>
        {
            entity.ToTable("OlusturulanRaporlar");
            entity.Property(x => x.RaporAdi).HasMaxLength(150).IsRequired();
            entity.Property(x => x.RaporTipi).HasMaxLength(50).IsRequired();
            entity.Property(x => x.FiltrelerJson).HasColumnType("longtext");
            entity.Property(x => x.RaporVerisiJson).HasColumnType("longtext");
            entity.HasIndex(x => x.OlusturulmaTarihiUtc);
        });
        
        modelBuilder.Entity<SmsAyarlari>(e =>
        {
            e.HasKey(x => x.Id);
            e.Property(x => x.OnayMesajSablonu).HasMaxLength(1800).IsRequired();
            e.Property(x => x.IptalMesajSablonu).HasMaxLength(1800).IsRequired();
            e.Property(x => x.GirisMesajSablonu).HasMaxLength(1800).IsRequired();
            e.Property(x => x.CikisMesajSablonu).HasMaxLength(1800).IsRequired();
        });
        modelBuilder.Entity<SmsGonderim>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.RezervasyonId, x.OlayAnahtari }).IsUnique();
            e.HasIndex(x => new { x.Durum, x.Id });
            e.Property(x => x.Telefon).HasMaxLength(25).IsRequired();
            e.Property(x => x.Mesaj).HasMaxLength(2500).IsRequired();
            e.Property(x => x.Durum).HasMaxLength(24).IsRequired();
            e.Property(x => x.OlayAnahtari).HasMaxLength(60).IsRequired();
            e.Property(x => x.JobId).HasMaxLength(100);
            e.Property(x => x.Hata).HasMaxLength(500);
        });
        
        modelBuilder.ConfigureWhatsApp();
        modelBuilder.ConfigureInstagram();
    }
}