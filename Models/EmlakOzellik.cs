namespace api_kiralama.Models;

public class EmlakOzellik
{
    public int Id { get; set; }
    public string OzellikAdi { get; set; } = String.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public OzellikGrubu Grup {get;set;} = null!;
    public int Kategori { get; set; }
    public List<Emlak> Emlaklar { get; set; } = new();
    public string? LogoUrl { get; set; }
}