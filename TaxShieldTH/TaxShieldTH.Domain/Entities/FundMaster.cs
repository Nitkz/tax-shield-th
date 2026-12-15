using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Entities;

public sealed record FundMaster
{
    [Key, Required] public string FundCode { get; init; } = string.Empty;
    public string? SecProjId { get; init; }
    [Required] public string FundNameTh { get; init; } = string.Empty;
    [Required] public string AmcName { get; init; } = string.Empty;
    public FundCategory Category { get; init; }
    [Required] public string BenchmarkSymbol { get; init; } = "NONE";
    [Range(0, 10)] public decimal TerPct { get; init; }
    [Range(0, 10)] public decimal MasterFundTerPct { get; init; }
    public FxPolicyType FxPolicy { get; init; }
    [Range(1, 8)] public int RiskLevel { get; init; } = 6;
    public TimeOnly CutoffTime { get; init; } = new(15, 30);
    public TimeOnly? CutoffTimeOverride { get; init; }
    [Range(0, 10)] public int SettlementDays { get; init; } = 2;
    public List<string> HolidayCountries { get; init; } = ["TH"];
    public DateOnly? LastTaxOrderDateOverride { get; init; }
    public TaxFundType TaxType { get; init; }
    public TaxFundAssetPolicy AssetPolicy { get; init; }
    [Range(0, 10)] public decimal FrontEndFeeActualPct { get; init; }
    [Range(0, 10)] public decimal SwitchingOutFeeActualPct { get; init; }
    public string? FeederMasterFundName { get; init; }
    public string? FeederCountry { get; init; }
    public string? PolicyDesc { get; init; }
    public string? InvestmentPolicyDesc { get; init; }
    public string? ManagementStyle { get; init; }
    public string? FxPolicyDesc { get; init; }
    public string? FactsheetPdfUrl { get; init; }
    public string? AmcFactsheetUrl { get; init; }

    [JsonIgnore] public TimeOnly EffectiveCutoffTime => CutoffTimeOverride ?? CutoffTime;
    [JsonIgnore] public decimal TotalFeeDragPct => TerPct + MasterFundTerPct;
    [JsonIgnore] public bool IsThaiEsg => Category is FundCategory.ThaiESG_Bond or FundCategory.ThaiESG_Equity;
    [JsonIgnore] public bool IsForeignRmf => Category is FundCategory.RMF_US or FundCategory.RMF_Global;
}
