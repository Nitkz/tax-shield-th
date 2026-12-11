namespace TaxShieldTH.Domain.Models;

public sealed record SimulationInput
{
    public decimal Budget { get; init; } = 167_098m;
    public decimal EsgSharePct { get; init; } = 40m;
    public decimal ExpectedEsgGrossReturnPct { get; init; } = 3.50m;
    public decimal ExpectedRmfGrossReturnPct { get; init; } = 8.50m;
    public decimal AvgEsgFeeDragPct { get; init; } = 0.50m;
    public decimal AvgRmfFeeDragPct { get; init; } = 0.95m;
}

public sealed record YearlyProjectionRow(
    int Year,
    decimal EsgValue,
    decimal RmfValue,
    decimal TotalPortfolioValue,
    decimal EffectiveCostBaseline,
    decimal NetGainWithTaxShield);

public sealed record TaxShieldSimulationResult(
    decimal Budget,
    decimal EsgAllocated,
    decimal RmfAllocated,
    decimal BaseBracketPortion,
    decimal OverflowBracketPortion,
    decimal TaxSavedBase,
    decimal TaxSavedOverflow,
    decimal TaxSavedTotal,
    decimal EffectiveCost,
    decimal TaxCushionPct,
    decimal FutureValue5Y,
    decimal EffectiveCagr5Y,
    decimal NominalCagr5Y,
    IReadOnlyList<YearlyProjectionRow> YearlyRows,
    IReadOnlyList<string> Warnings);

public sealed record QuantMetricsResult(
    bool HasSufficientData,
    int DataDaysCount,
    decimal CoverageYears,
    bool IsPartialHistory,
    decimal AnnualizedReturnPct,
    decimal AnnualizedVolatilityPct,
    decimal MaxDrawdownPct,
    decimal SharpeRatio,
    bool HasLowLiquidityWarning = false)
{
    public static QuantMetricsResult Insufficient(int daysCount) =>
        new(
            HasSufficientData: false,
            DataDaysCount: daysCount,
            CoverageYears: 0m,
            IsPartialHistory: true,
            AnnualizedReturnPct: 0m,
            AnnualizedVolatilityPct: 0m,
            MaxDrawdownPct: 0m,
            SharpeRatio: 0m);
}

public sealed record FxMacroSignal(
    decimal UsdThbClose,
    decimal UsdThbSma200,
    decimal DeviationFromSma200Pct,
    string RecommendedPolicy,
    string SummaryTh);
