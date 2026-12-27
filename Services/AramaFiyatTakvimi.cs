using api_kiralama.Dtos;
using api_kiralama.Models;

namespace api_kiralama.Services;

// [giriş, çıkış) aralığını yalnızca fiyat/indirim değişimlerinde böler.
internal sealed class AramaFiyatTakvimi
{
    private readonly List<Change> changes = new();
    private readonly record struct Change(DateOnly Day, int RateCount, decimal Rate,
        int DiscountCount, decimal Percent);

    public AramaFiyatTakvimi(IEnumerable<EmlakFiyat> rates, IEnumerable<EmlakIndirim> discounts)
    {
        foreach (var r in rates.Where(r => r.BitisTarihi > r.BaslangicTarihi))
        {
            changes.Add(new(r.BaslangicTarihi, 1, r.GecelikFiyat, 0, 0));
            changes.Add(new(r.BitisTarihi, -1, -r.GecelikFiyat, 0, 0));
        }
        foreach (var d in discounts.Where(d => d.BitisTarihi > d.BaslangicTarihi))
        {
            changes.Add(new(d.BaslangicTarihi, 0, 0, 1, d.IndirimYuzdesi));
            changes.Add(new(d.BitisTarihi, 0, 0, -1, -d.IndirimYuzdesi));
        }
        changes.Sort((a, b) => a.Day.CompareTo(b.Day));
    }

    public AramaFiyat? Quote(Emlak villa, DateOnly start, DateOnly end, AdvancedSearchRequest request)
    {
        if (start >= end) return null;
        int i = 0, rates = 0, discounts = 0;
        decimal price = 0, discount = 0, min = decimal.MaxValue, max = 0, subtotal = 0;
        var cursor = start;
        while (cursor < end)
        {
            while (i < changes.Count && changes[i].Day <= cursor)
            {
                var c = changes[i++];
                rates += c.RateCount;
                price += c.Rate;
                discounts += c.DiscountCount;
                discount += c.Percent;
            }
            if (rates != 1 || price < 0 || discounts > 1 || discount is < 0 or > 100)
                return null;

            var next = i == changes.Count || changes[i].Day >= end ? end : changes[i].Day;
            var nightly = discounts == 0 ? price :
                Math.Round(price * (100m - discount) / 100m, 2, MidpointRounding.AwayFromZero);
            min = Math.Min(min, nightly);
            max = Math.Max(max, nightly);
            subtotal += nightly * (next.DayNumber - cursor.DayNumber);
            cursor = next;
        }

        var nights = end.DayNumber - start.DayNumber;
        var cleaning = RezervasyonService.CalculateCleaningFee(villa, nights);
        var quote = new AramaFiyat(nights, min, max, subtotal, cleaning);
        var compared = request.FiyatTuru == "gecelik" ? max : quote.Toplam;
        return request.MaxFiyat is decimal ceiling && compared > ceiling ? null : quote;
    }
}
