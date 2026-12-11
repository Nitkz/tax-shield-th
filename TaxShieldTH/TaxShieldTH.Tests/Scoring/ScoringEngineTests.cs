using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Data.Seeding;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Models;
using TaxShieldTH.Services.Scoring;

namespace TaxShieldTH.Tests.Scoring;

public sealed class ScoringEngineTests
{
    private readonly TaxShieldCalculator _taxCalculator = new();
    private readonly QuantMetricsCalculator _quantCalculator = new();
    private readonly FundScoringEngine _scoringEngine = new();

    [Fact]
    public void TaxShieldCalculator_ExactBracketBoundary_166098_ComputesFull25PctCushion()
    {
        var profile = new TaxProfile
        {
            NetIncomeBeforeDeduction = 1_166_098m,
            TargetBudget = 166_098m,
            BaseBracketCap = 166_098m,
            BaseBracketRate = 0.25m,
            OverflowBracketRate = 0.20m,
            EsgSharePct = 40m
        };

        var res = _taxCalculator.Simulate(profile);

        Assert.Equal(166_098m, res.BaseBracketPortion);
        Assert.Equal(0m, res.OverflowBracketPortion);
        Assert.Equal(41_524.50m, res.TaxSavedTotal);
        Assert.Equal(124_573.50m, res.EffectiveCost);
        Assert.Equal(25.00m, res.TaxCushionPct);
        Assert.Equal(6, res.YearlyRows.Count); // Year 0..5
        Assert.True(res.EffectiveCagr5Y > res.NominalCagr5Y);
        Assert.Empty(res.Warnings);
    }

    [Theory]
    [InlineData(167_098, 41_724.50, 125_373.50, 24.97)]
    [InlineData(200_000, 48_304.90, 151_695.10, 24.15)]
    public void TaxShieldCalculator_OverflowBudgets_Blends25PctAnd20PctAccurately(
        decimal budget,
        decimal expectedTaxSaved,
        decimal expectedEffectiveCost,
        decimal expectedCushionPct)
    {
        var profile = new TaxProfile
        {
            NetIncomeBeforeDeduction = 1_166_098m,
            BaseBracketCap = 166_098m,
            BaseBracketRate = 0.25m,
            OverflowBracketRate = 0.20m
        };

        var sim = _taxCalculator.Simulate(profile, new SimulationInput { Budget = budget, EsgSharePct = 40m });

        Assert.Equal(expectedTaxSaved, sim.TaxSavedTotal);
        Assert.Equal(expectedEffectiveCost, sim.EffectiveCost);
        Assert.Equal(expectedCushionPct, sim.TaxCushionPct);
    }

    [Fact]
    public void TaxShieldCalculator_EmitsLegalCapWarning_WhenThaiEsgExceeds300k()
    {
        var profile = new TaxProfile { NetIncomeBeforeDeduction = 1_500_000m };
        var sim = _taxCalculator.Simulate(profile, new SimulationInput
        {
            Budget = 400_000m,
            EsgSharePct = 80m // 320,000 THB > 300,000 THB cap
        });

        Assert.Single(sim.Warnings);
        Assert.Contains("300,000", sim.Warnings[0]);
    }

    [Fact]
    public void QuantMetricsCalculator_FlatZeroVolatilitySeries_DoesNotThrowDivideByZero()
    {
        var start = new DateOnly(2025, 1, 1);
        var flatRecords = Enumerable.Range(0, 260)
            .Select(i => NavRecord.Create("FLAT-BOND", start.AddDays(i), 10.0000m))
            .ToList();

        var res = _quantCalculator.Evaluate(flatRecords, riskFreeRatePct: 2.25m);

        Assert.True(res.HasSufficientData);
        Assert.Equal(0m, res.AnnualizedReturnPct);
        Assert.Equal(0m, res.AnnualizedVolatilityPct);
        Assert.Equal(0m, res.MaxDrawdownPct);
        Assert.Equal(-3.00m, res.SharpeRatio); // Safe clamped negative Sharpe since 0% < 2.25% risk-free
    }

    [Fact]
    public void QuantMetricsCalculator_PartialHistory_FlagsPartialAndComputesExactDrawdown()
    {
        // ~1.5 years (~380 trading days < 700 days threshold) with a deliberate -10% peak-to-trough drop
        var start = new DateOnly(2025, 6, 1);
        var records = new List<NavRecord>();
        int dayOffset = 0;
        while (records.Count < 380)
        {
            var dt = start.AddDays(dayOffset++);
            if (dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            decimal nav = records.Count switch
            {
                < 100 => 10.00m + (records.Count * 0.02m), // Rises from 10.00 to 11.98
                100 => 12.00m,                              // Peak = 12.00
                150 => 10.80m,                              // Trough = 10.80 (-10.00% drawdown from 12.00)
                < 150 => 11.40m,
                _ => 11.00m + ((records.Count - 150) * 0.01m)
            };

            records.Add(NavRecord.Create("PARTIAL-ESG", dt, nav));
        }

        var metrics = _quantCalculator.Evaluate(records);

        Assert.True(metrics.HasSufficientData);
        Assert.True(metrics.IsPartialHistory);
        Assert.Equal(10.00m, metrics.MaxDrawdownPct);
        Assert.True(metrics.AnnualizedReturnPct > 0m);
    }

    [Fact]
    public void QuantMetricsCalculator_InsufficientHistoryUnder30Days_ReturnsInsufficient()
    {
        var start = new DateOnly(2026, 11, 1);
        var tiny = Enumerable.Range(0, 15)
            .Select(i => NavRecord.Create("NEW-FUND", start.AddDays(i), 10.0m + (i * 0.01m)))
            .ToList();

        var res = _quantCalculator.Evaluate(tiny);
        Assert.False(res.HasSufficientData);
    }

    [Theory]
    [InlineData(34.20, 33.00, FundScoringEngine.FxRecommendHedged, 25, 8)]      // +3.64% weak THB -> Hedged wins
    [InlineData(32.10, 33.00, FundScoringEngine.FxRecommendUnhedged, 10, 25)]   // -2.73% strong THB -> Unhedged wins
    [InlineData(33.15, 33.00, FundScoringEngine.FxRecommendDynamic, 20, 20)]    // +0.45% neutral -> Equal Hedged/Unhedged
    public void FundScoringEngine_ForeignRmfFxBonus_AdaptsToAllThreeUsdThbRegimes(
        decimal usdThbClose,
        decimal usdThbSma200,
        string expectedRecommendation,
        decimal expectedHedgedFxScore,
        decimal expectedUnhedgedFxScore)
    {
        var fxIndicator = MarketIndicator.Create("USDTHB", new DateOnly(2026, 12, 9), usdThbClose, 33.5m, usdThbSma200, 52m);
        var fxSignal = _scoringEngine.EvaluateFxSignal(fxIndicator);

        Assert.Equal(expectedRecommendation, fxSignal.RecommendedPolicy);

        var quant = new QuantMetricsResult(
            HasSufficientData: true,
            DataDaysCount: 756,
            CoverageYears: 3.0m,
            IsPartialHistory: false,
            AnnualizedReturnPct: 11.5m,
            AnnualizedVolatilityPct: 13.0m,
            MaxDrawdownPct: 14.0m,
            SharpeRatio: 0.71m);

        var hedgedFund = new FundMaster
        {
            FundCode = "RMF-H",
            Category = FundCategory.RMF_US,
            TerPct = 0.80m,
            MasterFundTerPct = 0.03m,
            FxPolicy = FxPolicyType.Hedged
        };

        var unhedgedFund = hedgedFund with
        {
            FundCode = "RMF-UH",
            FxPolicy = FxPolicyType.Unhedged
        };

        var now = DateTimeOffset.UtcNow;
        var hedgedScore = _scoringEngine.ScoreFund(hedgedFund, quant, taxCushionPct: 24.97m, fxSignal, now);
        var unhedgedScore = _scoringEngine.ScoreFund(unhedgedFund, quant, taxCushionPct: 24.97m, fxSignal, now);

        Assert.Equal(expectedHedgedFxScore, hedgedScore.RiskOrFxBonusScore);
        Assert.Equal(expectedUnhedgedFxScore, unhedgedScore.RiskOrFxBonusScore);
    }

    [Fact]
    public async Task FundRankingOrchestrator_ScoresAll8SeededFunds_AndPersistsToLiteDb()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var profileRepo = new LiteTaxProfileRepository(ctx);
        var fundRepo = new LiteFundMasterRepository(ctx);
        var navRepo = new LiteNavRecordRepository(ctx);
        var marketRepo = new LiteMarketIndicatorRepository(ctx);
        var scoreRepo = new LiteFundScoreRepository(ctx);

        var seeder = new DatabaseSeeder(ctx, profileRepo, fundRepo, navRepo, marketRepo);
        await seeder.SeedAsync();

        var orchestrator = new FundRankingOrchestrator(
            profileRepo,
            fundRepo,
            navRepo,
            marketRepo,
            scoreRepo,
            _taxCalculator,
            _quantCalculator,
            _scoringEngine);

        var ranked = await orchestrator.EvaluateAndSaveAllScoresAsync(
            new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(7)));

        Assert.Equal(8, ranked.Count);
        Assert.All(ranked, s => Assert.InRange(s.FinalScore, 1m, 100m));

        // Verify partial-history sovereign bond ThaiESG fund is flagged properly
        var partialFund = ranked.Single(s => s.FundCode == "K-ESGSI-THAIESG");
        Assert.True(partialFund.IsPartialHistory);
        Assert.Equal(40m, partialFund.SafetyOrEfficiencyScore); // Low bond drawdown vs ~24.97% tax cushion => full 40 safety points!

        var storedScores = await scoreRepo.GetAllAsync();
        Assert.Equal(8, storedScores.Count);
    }
}
