using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Models;

public sealed record FundCutoffSchedule(
    string FundCode,
    DateOnly LastTaxEligibleOrderDate,
    TimeOnly CutoffTime,
    DateTimeOffset CutoffTimestamp,
    int RemainingBusinessDays,
    TimeSpan TimeRemaining,
    CutoffAlertLevel AlertLevel,
    string NoteTh);

public sealed record DipSignalEvaluation(
    string FundCode,
    string BenchmarkSymbol,
    decimal? LatestClose,
    decimal? Sma20,
    decimal? Rsi14,
    DipActionSignal Signal,
    decimal RecommendedTrancheMultiplier,
    string ReasonTh);

public sealed record FundAllocationTarget(
    string FundCode,
    decimal TargetAmountThb);

public sealed record TrancheItem(
    int TrancheNo,
    DateOnly TargetDate,
    string FundCode,
    FundCategory Category,
    decimal PlannedAmountThb,
    DipActionSignal Signal,
    string SignalReasonTh,
    DateOnly LastTaxEligibleOrderDate,
    TimeOnly CutoffTime,
    CutoffAlertLevel CutoffAlert,
    int RemainingBusinessDaysToCutoff);

public sealed record DecemberExecutionPlan(
    int TaxYear,
    DateOnly AsOfDate,
    decimal TotalTargetBudgetThb,
    decimal TotalExecutedAmountThb,
    decimal TotalRemainingBudgetThb,
    int TrancheCount,
    IReadOnlyList<FundCutoffSchedule> CutoffSchedules,
    IReadOnlyList<DipSignalEvaluation> DipSignals,
    IReadOnlyList<TrancheItem> Tranches,
    IReadOnlyList<string> Warnings);

public sealed record RecordPurchaseRequest
{
    public int TaxYear { get; init; } = 2569;
    public string FundCode { get; init; } = string.Empty;
    public DateOnly PurchaseDate { get; init; }
    public decimal AmountThb { get; init; }
    public decimal? NavAtPurchase { get; init; }
    public int? TrancheNo { get; init; }
}

public sealed record MaturityCalculationResult(
    DateOnly EligibleSellDate,
    string MaturityRuleNote);
