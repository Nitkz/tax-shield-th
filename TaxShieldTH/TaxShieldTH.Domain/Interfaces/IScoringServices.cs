using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Domain.Interfaces;

public interface ITaxShieldCalculator
{
    decimal CalculateTaxSaved(decimal budget, TaxProfile profile);
    decimal CalculateTaxCushionPct(decimal budget, TaxProfile profile);
    TaxShieldSimulationResult Simulate(TaxProfile profile, SimulationInput? customInput = null);
}

public interface IQuantMetricsCalculator
{
    QuantMetricsResult Evaluate(
        IReadOnlyList<NavRecord> navHistory,
        decimal riskFreeRatePct = 2.25m,
        DateOnly? asOfDate = null);
}

public interface IFundScoringEngine
{
    FxMacroSignal EvaluateFxSignal(MarketIndicator? latestUsdThb);

    FundScore ScoreFund(
        FundMaster fund,
        QuantMetricsResult quant,
        decimal taxCushionPct,
        FxMacroSignal fxSignal,
        DateTimeOffset evaluatedAt);
}

public interface IFundRankingOrchestrator
{
    Task<IReadOnlyList<FundScore>> EvaluateAndSaveAllScoresAsync(
        DateTimeOffset? evaluatedAt = null,
        decimal riskFreeRatePct = 2.25m,
        CancellationToken ct = default);
}
