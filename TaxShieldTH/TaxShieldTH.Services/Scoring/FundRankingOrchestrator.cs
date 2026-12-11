using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Services.Scoring;

public sealed class FundRankingOrchestrator(
    ITaxProfileRepository taxProfileRepository,
    IFundMasterRepository fundMasterRepository,
    INavRecordRepository navRecordRepository,
    IMarketIndicatorRepository marketIndicatorRepository,
    IFundScoreRepository fundScoreRepository,
    ITaxShieldCalculator taxShieldCalculator,
    IQuantMetricsCalculator quantMetricsCalculator,
    IFundScoringEngine fundScoringEngine) : IFundRankingOrchestrator
{
    public async Task<IReadOnlyList<FundScore>> EvaluateAndSaveAllScoresAsync(
        DateTimeOffset? evaluatedAt = null,
        decimal riskFreeRatePct = 2.25m,
        CancellationToken ct = default)
    {
        var timestamp = evaluatedAt ?? DateTimeOffset.Now;
        var asOfDate = DateOnly.FromDateTime(timestamp.DateTime);

        var profile = await taxProfileRepository.GetActiveProfileAsync(ct: ct).ConfigureAwait(false);
        var taxCushionPct = taxShieldCalculator.CalculateTaxCushionPct(profile.TargetBudget, profile);

        var latestUsdThb = await marketIndicatorRepository.GetLatestAsync(BenchmarkSymbols.UsdThb, ct).ConfigureAwait(false);
        var fxSignal = fundScoringEngine.EvaluateFxSignal(latestUsdThb);

        var setEsgRecent = await marketIndicatorRepository.GetRangeAsync(
            BenchmarkSymbols.SetEsg,
            fromDate: asOfDate.AddDays(-25),
            toDate: asOfDate,
            ct: ct).ConfigureAwait(false);
        var setEsgLowLiquidity = HasConsecutiveFlatBars(setEsgRecent, maxAllowedFlatDays: 3);

        var funds = await fundMasterRepository.GetAllAsync(ct).ConfigureAwait(false);
        var scores = new List<FundScore>(funds.Count);

        foreach (var fund in funds)
        {
            var navHistory = await navRecordRepository.GetRangeAsync(
                fund.FundCode,
                fromDate: asOfDate.AddYears(-3).AddDays(-14),
                toDate: asOfDate,
                ct: ct).ConfigureAwait(false);

            var quant = quantMetricsCalculator.Evaluate(navHistory, riskFreeRatePct, asOfDate);
            if (setEsgLowLiquidity && fund.BenchmarkSymbol.Equals(BenchmarkSymbols.SetEsg, StringComparison.OrdinalIgnoreCase))
            {
                quant = quant with { HasLowLiquidityWarning = true };
            }

            var score = fundScoringEngine.ScoreFund(fund, quant, taxCushionPct, fxSignal, timestamp);
            scores.Add(score);
        }

        var ordered = scores
            .OrderByDescending(s => s.FinalScore)
            .ThenBy(s => s.TotalFeeDragPct)
            .ToList();

        if (ordered.Count > 0)
        {
            await fundScoreRepository.UpsertManyAsync(ordered, ct).ConfigureAwait(false);
        }

        return ordered;
    }

    private static bool HasConsecutiveFlatBars(IReadOnlyList<MarketIndicator> recent, int maxAllowedFlatDays)
    {
        if (recent.Count <= maxAllowedFlatDays + 1) return false;
        int streak = 0;
        for (int i = 1; i < recent.Count; i++)
        {
            if (recent[i].Close == recent[i - 1].Close)
            {
                streak++;
                if (streak > maxAllowedFlatDays) return true;
            }
            else
            {
                streak = 0;
            }
        }
        return false;
    }
}
