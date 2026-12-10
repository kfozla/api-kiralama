namespace api_kiralama.Dtos;

public sealed record KarZararAylikResponse(
    int Yil,
    int Ay,
    decimal ToplamKomisyon,
    decimal TekSeferlikGider,
    decimal SabitGider,
    decimal ToplamGider,
    decimal NetKarZarar,
    decimal? KarMarji
);

public sealed record KarZararYillikResponse(
    int Yil,
    decimal ToplamKomisyon,
    decimal TekSeferlikGider,
    decimal SabitGider,
    decimal ToplamGider,
    decimal NetKarZarar,
    decimal? KarMarji,
    List<KarZararAylikResponse> Aylar
);