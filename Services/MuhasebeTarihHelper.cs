namespace api_kiralama.Services;

public static class MuhasebeTarihHelper
{
    private static readonly TimeZoneInfo Istanbul =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");

    public static DateOnly BuAy()
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(
            DateTime.UtcNow,
            Istanbul);

        return new DateOnly(local.Year, local.Month, 1);
    }

    public static DateOnly AyBasi(DateOnly tarih)
        => new(tarih.Year, tarih.Month, 1);

    public static DateOnly SonrakiAy()
        => BuAy().AddMonths(1);
}