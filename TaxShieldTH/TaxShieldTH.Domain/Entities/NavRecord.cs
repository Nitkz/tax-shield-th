using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace TaxShieldTH.Domain.Entities;

public sealed record NavRecord
{
    [Key, Required] public string Id { get; init; } = string.Empty;
    [Required] public string FundCode { get; init; } = string.Empty;
    public DateOnly Date { get; init; }
    [Range(0.0001, 1_000_000)] public decimal Nav { get; init; }

    public static string CreateId(string fundCode, DateOnly date) =>
        $"{fundCode.Trim().ToUpperInvariant()}:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    public static NavRecord Create(string fundCode, DateOnly date, decimal nav) =>
        new()
        {
            Id = CreateId(fundCode, date),
            FundCode = fundCode.Trim(),
            Date = date,
            Nav = nav
        };
}
