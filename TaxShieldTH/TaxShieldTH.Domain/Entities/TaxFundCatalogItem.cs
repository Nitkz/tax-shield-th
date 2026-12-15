using System.ComponentModel.DataAnnotations;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Entities;

public sealed record TaxFundCatalogItem
{
    [Key, Required] public string ProjId { get; init; } = string.Empty;
    [Required] public string FundCode { get; init; } = string.Empty;
    public string FundNameTh { get; init; } = string.Empty;
    public string FundNameEn { get; init; } = string.Empty;
    public string AmcUniqueId { get; init; } = string.Empty;
    public string AmcNameTh { get; init; } = string.Empty;
    public TaxFundType TaxType { get; init; }
    public TaxFundAssetPolicy AssetPolicy { get; init; }
    public DateOnly? RegisDate { get; init; }
    public bool IsInActiveScreener { get; init; }
    public bool IsDeepSynced { get; init; }
    public DateTimeOffset? LastDeepSyncedAt { get; init; }
    public string? PolicyDesc { get; init; }
    public string? InvestmentPolicyDesc { get; init; }
    public string? ManagementStyle { get; init; }
    public string? FeederMasterFundName { get; init; }
    public string? FeederCountry { get; init; }
    public string? FxPolicyDesc { get; init; }
}
