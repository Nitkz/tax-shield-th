using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Data.Seeding;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Import;
using TaxShieldTH.DataCollector.Indicators;
using TaxShieldTH.DataCollector.Market;
using TaxShieldTH.DataCollector.Validation;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Models;
using TaxShieldTH.Services.Execution;
using TaxShieldTH.Services.Scoring;

namespace TaxShieldTH.Tests.Resilience;

public sealed class Plan06ResilienceGuardrailsTests
{
    [Fact]
    public async Task NetworkDisruption_Http500_FallsBackToOfflineSeedWithoutCrashing()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var profileRepo = new LiteTaxProfileRepository(ctx);
        var fundRepo = new LiteFundMasterRepository(ctx);
        var navRepo = new LiteNavRecordRepository(ctx);
        var marketRepo = new LiteMarketIndicatorRepository(ctx);

        var seeder = new DatabaseSeeder(ctx, profileRepo, fundRepo, navRepo, marketRepo);
        await seeder.SeedAsync();

        using var http = new HttpClient(new Always500HttpHandler());
        using var collector = new MarketDataCollector(
            http,
            marketRepo,
            Options.Create(new DataSourcesOptions()),
            NullLogger<MarketDataCollector>.Instance);

        var result = await collector.SyncSymbolAsync(BenchmarkSymbols.Spx, forceRefresh: true, asOfDate: new DateOnly(2026, 12, 10));

        Assert.True(result.Succeeded);
        Assert.True(result.UsedCache);
        Assert.Contains("Offline / Seed Mode", result.Message);
    }

    [Fact]
    public async Task OutlierSpikeFilter_Detects20PctSingleDayNavJump_AndForwardFillsCleanly()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var navRepo = new LiteNavRecordRepository(ctx);
        var importer = new CsvNavImportService(navRepo, new DataValidationService());

        // Day 2 has an erroneous +20% bad tick (10.0000 -> 12.0000 > 15% threshold), Day 3 returns to normal 10.0500
        var csvWithSpike = """
            FundCode,Date,Nav
            KKP GB THAIESG,2026-12-07,10.0000
            KKP GB THAIESG,2026-12-08,12.0000
            KKP GB THAIESG,2026-12-09,10.0500
            """;

        var importRes = await importer.ImportCsvAsync(csvWithSpike);
        Assert.Equal(3, importRes.RecordsUpserted);
        Assert.Contains(importRes.Warnings, w => w.Contains("Outlier", StringComparison.OrdinalIgnoreCase));

        var saved = await navRepo.GetRangeAsync("KKP GB THAIESG");
        Assert.Equal(3, saved.Count);
        Assert.Equal(10.0000m, saved[0].Nav);
        // Bad tick 12.0000 must be forward-filled with previous clean NAV 10.0000!
        Assert.Equal(10.0000m, saved[1].Nav);
        Assert.Equal(10.0500m, saved[2].Nav);

        // Verify Proxy Illiquidity detection (> 3 consecutive flat closes on TDEX.BK / SETESG)
        var validator = new DataValidationService();
        var flatBars = new[]
        {
            new RawPriceBar(new DateOnly(2026, 12, 1), 9.95m),
            new RawPriceBar(new DateOnly(2026, 12, 2), 9.95m),
            new RawPriceBar(new DateOnly(2026, 12, 3), 9.95m),
            new RawPriceBar(new DateOnly(2026, 12, 4), 9.95m),
            new RawPriceBar(new DateOnly(2026, 12, 8), 9.95m)
        };
        var marketCheck = validator.ValidateMarketSeries(BenchmarkSymbols.SetEsg, flatBars);
        Assert.True(marketCheck.HasLowLiquidityWarning);
    }

    [Fact]
    public void ShortHistoryPenaltyMatrix_200TradingDays_Multiplies80RawScoreBy080ToYield64()
    {
        var engine = new FundScoringEngine();

        // Construct a ThaiESG Bond fund whose raw pillars equal exactly 80.0:
        // 1) TerPct <= 0.35% -> FeeScore = 30.0
        // 2) MaxDrawdown 2.0% vs TaxCushion 25.0% (margin +23% >= 10%) -> SafetyScore = 40.0
        // 3) SharpeRatio = 0.1667 in [-0.5, +1.5] -> ((0.1666667 - (-0.5)) / 2.0) * 30 = 10.0
        // Raw Total = 30.0 + 40.0 + 10.0 = 80.0
        var fund = new FundMaster
        {
            FundCode = "NEW-ESG-200D",
            Category = FundCategory.ThaiESG_Bond,
            TerPct = 0.35m,
            MasterFundTerPct = 0.00m
        };

        var quant200Days = new QuantMetricsResult(
            HasSufficientData: true,
            DataDaysCount: 200,
            CoverageYears: 0.79m,
            IsPartialHistory: true,
            AnnualizedReturnPct: 3.25m,
            AnnualizedVolatilityPct: 6.00m,
            MaxDrawdownPct: 2.00m,
            SharpeRatio: 0.1667m);

        var fxNeutral = engine.EvaluateFxSignal(null);
        var scored = engine.ScoreFund(fund, quant200Days, taxCushionPct: 25.00m, fxNeutral, DateTimeOffset.UtcNow);

        Assert.Equal(80.00m, scored.RawScore);
        Assert.Equal(0.80m, scored.HistoryPenaltyMultiplier);
        Assert.Equal("Short History (< 1.5Y)", scored.HistoryStatusBadge);
        Assert.Equal(64.00m, scored.FinalScore);

        // Verify remaining tiers of the Penalty Matrix
        Assert.Equal(0.00m, FundScoringEngine.ResolveHistoryPenalty(95).Multiplier);
        Assert.Equal(0.90m, FundScoringEngine.ResolveHistoryPenalty(450).Multiplier);
        Assert.Equal(1.00m, FundScoringEngine.ResolveHistoryPenalty(720).Multiplier);
    }

    [Fact]
    public void DynamicTrancheRebalancing_OverExecutionBy10k_ReducesRemainingTranchesToKeepExactTargetBudget()
    {
        var planner = new TranchePlannerService(null!, null!, null!, null!, null!, null!, null!, null!);

        // Target budget = 150,000 THB (originally 3 tranches of 50,000 THB each)
        // User over-executes Tranche 1 at 60,000 THB (+10,000 THB extra)
        var unexecutedTranches2And3 = new[]
        {
            new TrancheItem(2, new DateOnly(2026, 12, 15), "SCBRMS&P500", FundCategory.RMF_US, 50_000m, DipActionSignal.Scheduled, "", new DateOnly(2026, 12, 29), new TimeOnly(15, 30), CutoffAlertLevel.Normal, 10),
            new TrancheItem(3, new DateOnly(2026, 12, 22), "SCBRMS&P500", FundCategory.RMF_US, 50_000m, DipActionSignal.Scheduled, "", new DateOnly(2026, 12, 29), new TimeOnly(15, 30), CutoffAlertLevel.Normal, 5)
        };

        var rebalancedOver = planner.RebalanceRemainingTranches(
            targetBudgetThb: 150_000m,
            totalExecutedAmountThb: 60_000m,
            unexecutedTranches: unexecutedTranches2And3);

        Assert.Equal(2, rebalancedOver.Count);
        Assert.Equal(45_000m, rebalancedOver[0].PlannedAmountThb);
        Assert.Equal(45_000m, rebalancedOver[1].PlannedAmountThb);
        Assert.Equal(150_000m, 60_000m + rebalancedOver.Sum(t => t.PlannedAmountThb));

        // Under-execution test: Tranche 1 bought only 40,000 THB (-10,000 shortfall), Tranche 2 has BUY DIP signal -> absorbs +10,000!
        var dipTranches = new[]
        {
            unexecutedTranches2And3[0] with { Signal = DipActionSignal.BuyDip },
            unexecutedTranches2And3[1]
        };

        var rebalancedUnder = planner.RebalanceRemainingTranches(
            targetBudgetThb: 150_000m,
            totalExecutedAmountThb: 40_000m,
            unexecutedTranches: dipTranches);

        Assert.Equal(60_000m, rebalancedUnder[0].PlannedAmountThb);
        Assert.Equal(50_000m, rebalancedUnder[1].PlannedAmountThb);
        Assert.Equal(150_000m, 40_000m + rebalancedUnder.Sum(t => t.PlannedAmountThb));
    }

    [Fact]
    public async Task LiteDbConcurrency_50ParallelWrites_CompletesWithZeroLockExceptions_AndMemoryCacheWorks()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        using var memCache = new MemoryCache(new MemoryCacheOptions());

        var fundRepo = new LiteFundMasterRepository(ctx, memCache);
        var lotRepo = new LiteTaxLotRepository(ctx);

        await fundRepo.UpsertAsync(new FundMaster
        {
            FundCode = "CONCURRENT-ESG",
            FundNameTh = "กองทุนทดสอบ Concurrency",
            AmcName = "บลจ.ทดสอบ",
            Category = FundCategory.ThaiESG_Bond,
            TerPct = 0.40m
        });

        // Prime IMemoryCache read hit
        var cachedRead = await fundRepo.GetByCodeAsync("CONCURRENT-ESG");
        Assert.NotNull(cachedRead);

        // Fire 50 simultaneous write operations across ThreadPool threads
        var writeTasks = Enumerable.Range(1, 50).Select(i => Task.Run(async () =>
        {
            await ctx.ExecuteWriteAsync(db =>
            {
                var col = db.GetCollection<TaxLot>(LiteDbContext.TaxLotsCollection);
                col.Upsert(new TaxLot
                {
                    Id = Guid.NewGuid(),
                    TaxYear = 2569,
                    FundCode = "CONCURRENT-ESG",
                    Category = FundCategory.ThaiESG_Bond,
                    TrancheNo = i,
                    PurchaseDate = new DateOnly(2026, 12, 15),
                    AmountThb = 1_000m + i,
                    EligibleSellDate = new DateOnly(2031, 12, 15),
                    Status = TaxLotStatus.Executed
                });
            });
        })).ToArray();

        await Task.WhenAll(writeTasks);

        var allLots = await lotRepo.GetAllAsync(2569);
        Assert.Equal(50, allLots.Count);
    }

    private sealed class Always500HttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }
}
