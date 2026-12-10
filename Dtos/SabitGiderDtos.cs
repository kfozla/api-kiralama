using System.ComponentModel.DataAnnotations;

namespace api_kiralama.Dtos;

public sealed class SabitGiderCreateRequest
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public string Ad { get; set; } = string.Empty;

    [Range(typeof(decimal), "0.01", "999999999999.99")]
    public decimal Tutar { get; set; }

    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string Kategori { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Aciklama { get; set; }

    // Ornek: 2026-12-01
    public DateOnly BaslangicAyi { get; set; }
}

public sealed class SabitGiderUpdateRequest
{
    [Required]
    [StringLength(200, MinimumLength = 1)]
    public string Ad { get; set; } = string.Empty;

    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string Kategori { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? Aciklama { get; set; }
}

public sealed class SabitGiderTutarUpdateRequest
{
    [Range(typeof(decimal), "0.01", "999999999999.99")]
    public decimal Tutar { get; set; }
}

public sealed record SabitGiderResponse(
    int Id,
    string Ad,
    string Kategori,
    string? Aciklama,
    DateOnly BaslangicAyi,
    DateOnly? BitisAyi,
    decimal? GuncelTutar,
    bool IsActive
);