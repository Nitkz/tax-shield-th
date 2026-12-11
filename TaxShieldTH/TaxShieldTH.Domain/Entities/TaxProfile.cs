using System.ComponentModel.DataAnnotations;

namespace TaxShieldTH.Domain.Entities;

public sealed record TaxProfile
{
    [Key] public int Id { get; init; } = 1;
    [Range(2560, 2600)] public int TaxYear { get; init; } = 2569;
    [Range(0, 100_000_000)] public decimal NetIncomeBeforeDeduction { get; init; } = 1_166_098m;
    [Range(0, 10_000_000)] public decimal TargetBudget { get; init; } = 167_098m;
    [Range(0, 10_000_000)] public decimal BaseBracketCap { get; init; } = 166_098m;
    [Range(0, 1)] public decimal BaseBracketRate { get; init; } = 0.25m;
    [Range(0, 1)] public decimal OverflowBracketRate { get; init; } = 0.20m;
    [Range(0, 100)] public decimal EsgSharePct { get; init; } = 40m;
    public DateOnly? BirthDate { get; init; }
    public DateOnly? FirstRmfPurchaseDate { get; init; }
}
