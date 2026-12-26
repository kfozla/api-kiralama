using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace api_kiralama.Models;

public sealed class AiButce
{
    [Key,DatabaseGenerated(DatabaseGeneratedOption.None)] public int Id { get; set; } = 1;
    public int Surum { get; set; }
    public long Sira { get; set; }
    public long LimitSent { get; set; }
    public bool Durdur { get; set; }
    public string Tarifeler { get; set; } = "[]";
    public long? Degistiren { get; set; }
    public DateTime? DegisimUtc { get; set; }
}

// Her dış çağrı bir satır. Mesaj, yanıt, URL, müşteri kimliği ve erişim anahtarı kaydedilmez.
[Index(nameof(Ay),nameof(Gun))]
[Index(nameof(Ay),nameof(Durum))]
public sealed class AiKullanim
{
    public long Id { get; set; }
    public DateTime BaslamaUtc { get; set; }
    public int Ay { get; set; } // Europe/Istanbul, yyyyMM
    public int Gun { get; set; }
    [MaxLength(20)] public string Kaynak { get; set; } = "";
    [MaxLength(128)] public string Model { get; set; } = "";
    [MaxLength(16)] public string Durum { get; set; } = "Bekliyor";
    public int? HttpKod { get; set; }
    public int Giris { get; set; }
    public int Onbellek { get; set; }
    public int Cikis { get; set; }
    // 1 USD = 10^10 birim. Bir milyon token fiyatı dört ondalığa kadar tam saklanır.
    public long Tutar { get; set; }
    public long Ayrilan { get; set; }
    public long? GirisFiyati { get; set; }
    public long? OnbellekFiyati { get; set; }
    public long? CikisFiyati { get; set; }
}
