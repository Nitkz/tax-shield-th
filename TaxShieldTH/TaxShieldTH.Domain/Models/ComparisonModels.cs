using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Models;

public enum ComparisonTimeframe
{
    M3 = 0,
    M6 = 1,
    Y1 = 2,
    Y3 = 3,
    MaxCommon = 4
}

public sealed record NormalizedNavPoint(
    DateOnly Date,
    decimal NormalizedIndex);

public sealed record NormalizedFundSeries(
    string FundCode,
    IReadOnlyList<NormalizedNavPoint> Points);

public sealed record TaxFundComparisonRow(
    string FundCode,
    string FundNameTh,
    string AmcName,
    TaxFundType TaxType,
    TaxFundAssetPolicy AssetPolicy,
    FxPolicyType FxPolicy,
    int RiskLevel,
    decimal TaxCushionPct,
    DateOnly ProjectedUnlockDate,
    decimal LockupYears,
    string TaxQuotaNoteTh,
    decimal Return3MPct,
    decimal Return6MPct,
    decimal Return1YPct,
    decimal AnnualizedReturn3YPct,
    decimal TaxAdjustedEffectiveCagr5YPct,
    decimal FinalScore,
    string HistoryPenaltyLabel,
    decimal MaxDrawdownPct,
    decimal TaxCushionSafetyMarginPct,
    int MaxRecoveryDays,
    decimal AnnualizedVolatilityPct,
    decimal SharpeRatio,
    decimal SortinoRatio,
    decimal CalmarRatio,
    decimal FrontEndFeePct,
    decimal AnnualTotalTerPct,
    decimal SwitchingOutFeePct,
    decimal FiveYearTotalFeeDragThb,
    decimal FiveYearTotalFeeDragPct);

public sealed record PairwiseCorrelationEntry(
    string FundCodeA,
    string FundCodeB,
    decimal Correlation);

public sealed record TaxFundComparisonResult(
    ComparisonTimeframe Timeframe,
    DateOnly CommonStartDate,
    DateOnly CommonEndDate,
    decimal TaxBreakEvenFloorIndex,
    IReadOnlyList<NormalizedFundSeries> NormalizedSeries,
    IReadOnlyList<TaxFundComparisonRow> FundRows,
    IReadOnlyDictionary<string, string> WinnerByMetric,
    IReadOnlyList<PairwiseCorrelationEntry> Correlations,
    IReadOnlyList<string> Warnings);

public sealed record CompareSyncProgress(
    string JobId,
    int CurrentStep,
    int TotalSteps,
    string CurrentFundCode,
    bool IsCompleted,
    bool Succeeded,
    string Message,
    TaxFundComparisonResult? Result = null);
