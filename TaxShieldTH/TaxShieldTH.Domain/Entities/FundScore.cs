using System.ComponentModel.DataAnnotations;

namespace TaxShieldTH.Domain.Entities;

public sealed record FundScore
{
    [Key, Required] public string FundCode { get; init; } = string.Empty;
    public DateTimeOffset EvaluatedAt { get; init; }
    public int DataDaysCount { get; init; }
    public bool IsPartialHistory { get; init; }
    public string HistoryStatusBadge { get; init; } = "Full History (3Y)";
    public decimal HistoryPenaltyMultiplier { get; init; } = 1.00m;
    public bool HasLowLiquidityWarning { get; init; }
    public decimal AnnualizedReturn3Y { get; init; }
    public decimal Volatility3Y { get; init; }
    public decimal MaxDrawdown3Y { get; init; }
    public decimal SharpeRatio3Y { get; init; }
    public decimal TotalFeeDragPct { get; init; }
    public decimal TaxCushionPct { get; init; }
    public decimal EffectiveCagr5Y { get; init; }
    public decimal FeeScore { get; init; }
    public decimal SafetyOrEfficiencyScore { get; init; }
    public decimal RiskOrFxBonusScore { get; init; }
    [Range(0, 100)] public decimal RawScore { get; init; }
    [Range(0, 100)] public decimal FinalScore { get; init; }
    public string FxRecommendation { get; init; } = string.Empty;
    public string RationaleSummary { get; init; } = string.Empty;
}
