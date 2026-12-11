using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Data.Seeding;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Holidays;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Models;
using TaxShieldTH.Services.Execution;
using TaxShieldTH.Services.Scoring;

namespace TaxShieldTH.Tests.Execution;

public sealed class ExecutionTrackerTests
{
    [Fact]
    public void CalculateEligibleSellDate_ThaiEsg_SupportsStandardAndLeapYearDayForDay()
    {
        var svc = CreateCutoffServiceWithInMemoryDb(out _, out _, out _);
        var profile = new TaxProfile();

        var normal = svc.CalculateEligibleSellDate(FundCategory.ThaiESG_Equity, new DateOnly(2026, 12, 15), profile);
        Assert.Equal(new DateOnly(2031, 12, 15), normal.EligibleSellDate);

        // Leap day purchase Feb 29, 2024 -> non-leap year 2029 advances safely to March 1, 2029
        var leap = svc.CalculateEligibleSellDate(FundCategory.ThaiESG_Bond, new DateOnly(2024, 2, 29), profile);
        Assert.Equal(new DateOnly(2029, 3, 1), leap.EligibleSellDate);
    }

    [Fact]
    public void CalculateEligibleSellDate_Rmf_EnforcesBoth5YearFromFirstPurchaseAndAge55()
    {
        var svc = CreateCutoffServiceWithInMemoryDb(out _, out _, out _);

        // Case A: Young investor (born 1988-06-15 -> turns 55 on 2043-06-15, which is later than 5Y holding)
        var youngProfile = new TaxProfile
        {
            BirthDate = new DateOnly(1988, 6, 15),
            FirstRmfPurchaseDate = new DateOnly(2024, 12, 18)
        };
        var resYoung = svc.CalculateEligibleSellDate(FundCategory.RMF_US, new DateOnly(2026, 12, 15), youngProfile);
        Assert.Equal(new DateOnly(2043, 6, 15), resYoung.EligibleSellDate);

        // Case B: Older investor (born 1970-01-10 -> already 56 in Dec 2026, but first RMF bought 2025-12-20 -> unlocks 2030-12-20)
        var olderProfile = new TaxProfile
        {
            BirthDate = new DateOnly(1970, 1, 10),
            FirstRmfPurchaseDate = new DateOnly(2025, 12, 20)
        };
        var resOlder = svc.CalculateEligibleSellDate(FundCategory.RMF_Global, new DateOnly(2026, 12, 15), olderProfile);
        Assert.Equal(new DateOnly(2030, 12, 20), resOlder.EligibleSellDate);
    }

    [Fact]
    public void DipSignalEvaluator_MandatoryDeadlineOverride_BeatsOverboughtRsiWhenWithin3BusinessDays()
    {
        var evaluator = new DipSignalEvaluator();
        var fund = new FundMaster
        {
            FundCode = "SCBRMS&P500",
            Category = FundCategory.RMF_US,
            BenchmarkSymbol = BenchmarkSymbols.Spx
        };

        var overboughtSpx = MarketIndicator.Create(
            BenchmarkSymbols.Spx,
            new DateOnly(2026, 12, 24),
            close: 7550m,
            sma20: 7350m,
            sma200: 7100m,
            rsi14: 78.5m);

        var tightCutoff = new FundCutoffSchedule(
            FundCode: "SCBRMS&P500",
            LastTaxEligibleOrderDate: new DateOnly(2026, 12, 30),
            CutoffTime: new TimeOnly(15, 30),
            CutoffTimestamp: new DateTimeOffset(2026, 12, 30, 15, 30, 0, TimeSpan.FromHours(7)),
            RemainingBusinessDays: 3,
            TimeRemaining: TimeSpan.FromDays(4),
            AlertLevel: CutoffAlertLevel.Warning,
            NoteTh: "ใกล้ปิดรับ");

        var signal = evaluator.Evaluate(fund, overboughtSpx, tightCutoff);
        Assert.Equal(DipActionSignal.MandatoryDeadlineOverride, signal.Signal);

        // When plenty of days remain (e.g., 10 business days), RSI 78.5 returns Wait
        var earlyCutoff = tightCutoff with { RemainingBusinessDays = 10, AlertLevel = CutoffAlertLevel.Normal };
        var earlySignal = evaluator.Evaluate(fund, overboughtSpx, earlyCutoff);
        Assert.Equal(DipActionSignal.Wait, earlySignal.Signal);

        // When Close < SMA20 or RSI < 40, returns BuyDip
        var dipSpx = overboughtSpx with { Close = 7200m, Rsi14 = 38.0m };
        var dipSignal = evaluator.Evaluate(fund, dipSpx, earlyCutoff);
        Assert.Equal(DipActionSignal.BuyDip, dipSignal.Signal);
    }

    [Fact]
    public async Task TranchePlanner_AvoidsAllThaiAndForeignHolidays_AndRecalculatesAfterRecordedPurchase()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var profileRepo = new LiteTaxProfileRepository(ctx);
        var fundRepo = new LiteFundMasterRepository(ctx);
        var navRepo = new LiteNavRecordRepository(ctx);
        var marketRepo = new LiteMarketIndicatorRepository(ctx);
        var scoreRepo = new LiteFundScoreRepository(ctx);
        var lotRepo = new LiteTaxLotRepository(ctx);

        var seeder = new DatabaseSeeder(ctx, profileRepo, fundRepo, navRepo, marketRepo);
        await seeder.SeedAsync();

        var ranking = new FundRankingOrchestrator(
            profileRepo, fundRepo, navRepo, marketRepo, scoreRepo,
            new TaxShieldCalculator(), new QuantMetricsCalculator(), new FundScoringEngine());
        await ranking.EvaluateAndSaveAllScoresAsync(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(7)));

        var holidaySvc = CreateOfflineHolidayService();
        var cutoffSvc = new CutoffAndMaturityService(holidaySvc, profileRepo, fundRepo, lotRepo);
        var dipEval = new DipSignalEvaluator();
        var planner = new TranchePlannerService(
            profileRepo, fundRepo, scoreRepo, marketRepo, lotRepo, holidaySvc, cutoffSvc, dipEval);

        // Plan from Sunday Dec 6, 2026 across 4 tranches for a ThaiESG fund + Global LU RMF fund
        var asOf = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(7));
        var customTargets = new[]
        {
            new FundAllocationTarget("KKP GB THAIESG", 67_098m),
            new FundAllocationTarget("K-WORLDXRMF", 100_000m)
        };

        var initialPlan = await planner.BuildDecemberPlanAsync(asOf, trancheCount: 4, customAllocations: customTargets);

        Assert.Equal(167_098m, initialPlan.TotalTargetBudgetThb);
        Assert.Equal(0m, initialPlan.TotalExecutedAmountThb);
        Assert.Equal(167_098m, initialPlan.TotalRemainingBudgetThb);
        Assert.Equal(167_098m, initialPlan.Tranches.Sum(t => t.PlannedAmountThb));

        // Every planned date must NOT be weekend, Thai holiday (Dec 7 observed, Dec 10, Dec 31), or US/LU holiday (Dec 25, Dec 26)
        var forbiddenDates = new HashSet<DateOnly>
        {
            new(2026, 12, 7),  // Thai Father's Day observed (Monday)
            new(2026, 12, 10), // Thai Constitution Day (Thursday)
            new(2026, 12, 25), // Christmas Day
            new(2026, 12, 26), // St. Stephen's Day / Weekend
            new(2026, 12, 31)  // New Year's Eve
        };

        foreach (var tranche in initialPlan.Tranches)
        {
            Assert.NotEqual(DayOfWeek.Saturday, tranche.TargetDate.DayOfWeek);
            Assert.NotEqual(DayOfWeek.Sunday, tranche.TargetDate.DayOfWeek);
            Assert.DoesNotContain(tranche.TargetDate, forbiddenDates);
            Assert.True(tranche.TargetDate <= tranche.LastTaxEligibleOrderDate);
        }

        // Now record an actual purchase of 25,000 THB on K-WORLDXRMF and verify remaining tranches recalculate!
        var executedLot = await cutoffSvc.RecordExecutionAsync(new RecordPurchaseRequest
        {
            TaxYear = 2569,
            FundCode = "K-WORLDXRMF",
            PurchaseDate = new DateOnly(2026, 12, 8),
            AmountThb = 25_000m,
            NavAtPurchase = 12.5000m,
            TrancheNo = 1
        });

        Assert.Equal(2000.0000m, executedLot.Units);
        Assert.Equal(TaxLotStatus.Executed, executedLot.Status);

        var updatedPlan = await planner.BuildDecemberPlanAsync(asOf, trancheCount: 4, customAllocations: customTargets);
        Assert.Equal(25_000m, updatedPlan.TotalExecutedAmountThb);
        Assert.Equal(142_098m, updatedPlan.TotalRemainingBudgetThb);
        Assert.Equal(142_098m, updatedPlan.Tranches.Sum(t => t.PlannedAmountThb));

        // Verify Markdown and CSV exporters
        var exporter = new ExecutionPlanExporter();
        var md = exporter.ExportPlanToMarkdown(updatedPlan);
        var csvBytes = exporter.ExportPlanToCsvBytesWithBom(updatedPlan);
        var lotsCsv = exporter.ExportTaxLotsToCsv([executedLot]);

        Assert.Contains("142,098.00", md);
        Assert.Contains("K-WORLDXRMF", md);
        // UTF-8 BOM check (0xEF, 0xBB, 0xBF)
        Assert.Equal(0xEF, csvBytes[0]);
        Assert.Equal(0xBB, csvBytes[1]);
        Assert.Equal(0xBF, csvBytes[2]);
        Assert.Contains("2000.0000", lotsCsv);
    }

    private static CutoffAndMaturityService CreateCutoffServiceWithInMemoryDb(
        out LiteDbContext ctx,
        out LiteTaxProfileRepository profileRepo,
        out LiteTaxLotRepository lotRepo)
    {
        ctx = new LiteDbContext(new MemoryStream());
        profileRepo = new LiteTaxProfileRepository(ctx);
        var fundRepo = new LiteFundMasterRepository(ctx);
        lotRepo = new LiteTaxLotRepository(ctx);
        return new CutoffAndMaturityService(CreateOfflineHolidayService(), profileRepo, fundRepo, lotRepo);
    }

    private static HolidayCalendarService CreateOfflineHolidayService()
    {
        var offlineHandler = new OfflineHttpHandler();
        return new HolidayCalendarService(
            new HttpClient(offlineHandler),
            Options.Create(new DataSourcesOptions()),
            NullLogger<HolidayCalendarService>.Instance);
    }

    private sealed class OfflineHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
