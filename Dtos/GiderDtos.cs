using System.ComponentModel.DataAnnotations;

namespace api_kiralama.Dtos;

public sealed class GiderRequest
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public string Ad { get; set; } = string.Empty;

    [Range(typeof(decimal), "0.01", "999999999999.99")]
    public decimal Tutar { get; set; }

    public DateOnly Tarih { get; set; }

    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string Kategori { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Aciklama { get; set; }

    public int? EmlakId { get; set; }
}

public sealed record GiderResponse(
    int Id,
    string Ad,
    decimal Tutar,
    DateOnly Tarih,
    string Kategori,
    string? Aciklama,
    int? EmlakId,
    DateTime CreatedAt
);

public sealed record GiderListResponse(
    List<GiderResponse> Items,
    int Page,
    int PageSize,
    int TotalCount,
    int TotalPages
);