using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace api_kiralama.Models;

public sealed class NetgsmAyar
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public int Id { get; set; } = 1;
    [ConcurrencyCheck] public int Surum { get; set; }
    public bool Sandbox { get; set; } = true;
    public bool Bagli { get; set; }
    public bool CanliGonderim { get; set; }
    [MaxLength(50)] public string TestBaslik { get; set; } = "TESTHEADER";
    [MaxLength(50)] public string CanliBaslik { get; set; } = "";
    [MaxLength(128)] public string TestKullanici { get; set; } = "";
    public string? TestSifreli { get; set; }
    public string? CanliSifreli { get; set; }
    public long Degistiren { get; set; }
    public DateTime DegisimUtc { get; set; }
    public DateTime? TestDogrulamaUtc { get; set; }
    public DateTime? CanliDogrulamaUtc { get; set; }
}
