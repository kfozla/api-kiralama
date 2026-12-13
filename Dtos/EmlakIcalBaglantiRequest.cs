using System.ComponentModel.DataAnnotations;

namespace api_kiralama.Dtos;

public class EmlakIcalBaglantiRequest
{
    [Range(1, int.MaxValue)]
    public int EmlakId { get; set; }

    [Required]
    [MaxLength(100)]
    public string Ad { get; set; } = "";

    [Required]
    [MaxLength(2048)]
    public string IcalUrl { get; set; } = "";
}