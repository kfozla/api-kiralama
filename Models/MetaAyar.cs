using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace api_kiralama.Models;

public sealed class MetaAyar
{
    [Key, DatabaseGenerated(DatabaseGeneratedOption.None)] public int Id { get; set; } = 1;
    [ConcurrencyCheck] public int Surum { get; set; }
    public string ProfilSifreli { get; set; } = "";
    public long Degistiren { get; set; }
    public DateTime DegisimUtc { get; set; }
}
