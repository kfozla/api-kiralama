using api_kiralama.Models;

namespace api_kiralama.Dtos;

public class RezervasyonDurumRequest
{
    public RezervasyonDurumu Durum { get; set; }
    
    // null: SMS ayarını kullan
    // // true: Bu rezervasyon için SMS gönder
    // // false: Bu rezervasyon için SMS gönderme
    public bool? SmsGonderilsinMi { get; set; }
}