using System.ComponentModel.DataAnnotations;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Entities;

public sealed record TaxLot
{
    [Key] public Guid Id { get; init; } = Guid.NewGuid();
    public int TaxYear { get; init; } = 2569;
    [Required] public string FundCode { get; init; } = string.Empty;
    public FundCategory Category { get; init; }
    public int? TrancheNo { get; init; }
    public DateOnly PurchaseDate { get; init; }
    [Range(0, 10_000_000)] public decimal AmountThb { get; init; }
    public decimal? NavAtPurchase { get; init; }
    public decimal? Units { get; init; }
    public DateOnly EligibleSellDate { get; init; }
    public string MaturityRuleNote { get; init; } = string.Empty;
    public TaxLotStatus Status { get; init; } = TaxLotStatus.Planned;
}
