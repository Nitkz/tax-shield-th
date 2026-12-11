using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Data.Seeding;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Tests.Data;

public sealed class LiteDbRepositoryTests
{
    [Fact]
    public async Task TaxProfile_RoundTrip_PreservesNullableAndNonNullDateOnly()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var repo = new LiteTaxProfileRepository(ctx);

        var initial = new TaxProfile
        {
            Id = 2569,
            TaxYear = 2569,
            TargetBudget = 175_000m,
            EsgSharePct = 45m,
            BirthDate = new DateOnly(1990, 2, 28),
            FirstRmfPurchaseDate = null
        };

        await repo.UpsertProfileAsync(initial);
        var loaded = await repo.GetActiveProfileAsync(2569);

        Assert.Equal(175_000m, loaded.TargetBudget);
        Assert.Equal(45m, loaded.EsgSharePct);
        Assert.Equal(new DateOnly(1990, 2, 28), loaded.BirthDate);
        Assert.Null(loaded.FirstRmfPurchaseDate);
    }

    [Fact]
    public async Task FundMaster_RoundTrip_PreservesTimeOnlyEnumsAndComputedFeeDrag()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var repo = new LiteFundMasterRepository(ctx);

        var fund = new FundMaster
        {
            FundCode = "SCBRMS&P500",
            SecProjId = "M0412_2563",
            FundNameTh = "กองทุนเปิดไทยพาณิชย์ หุ้นยูเอส เพื่อการเลี้ยงชีพ",
            AmcName = "บลจ.ไทยพาณิชย์",
            Category = FundCategory.RMF_US,
            BenchmarkSymbol = BenchmarkSymbols.Spx,
            TerPct = 0.80m,
            MasterFundTerPct = 0.03m,
            FxPolicy = FxPolicyType.Hedged,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(14, 45),
            SettlementDays = 3,
            HolidayCountries = ["TH", "US"],
            LastTaxOrderDateOverride = new DateOnly(2026, 12, 29)
        };

        await repo.UpsertAsync(fund);

        var byCode = await repo.GetByCodeAsync("SCBRMS&P500");
        Assert.NotNull(byCode);
        Assert.Equal(new TimeOnly(14, 45), byCode.CutoffTime);
        Assert.Equal(new DateOnly(2026, 12, 29), byCode.LastTaxOrderDateOverride);
        Assert.Equal(0.83m, byCode.TotalFeeDragPct);
        Assert.True(byCode.IsForeignRmf);
        Assert.False(byCode.IsThaiEsg);

        var rmfUsList = await repo.GetByCategoryAsync(FundCategory.RMF_US);
        Assert.Single(rmfUsList);
    }

    [Fact]
    public async Task NavRecord_BulkUpsert_IsIdempotent_AndSupportsDateRangeQueries()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var repo = new LiteNavRecordRepository(ctx);

        var batch1 = new[]
        {
            NavRecord.Create("KKP GB THAIESG", new DateOnly(2026, 12, 1), 10.5000m),
            NavRecord.Create("KKP GB THAIESG", new DateOnly(2026, 12, 2), 10.5100m),
            NavRecord.Create("KKP GB THAIESG", new DateOnly(2026, 12, 3), 10.5200m)
        };

        await repo.UpsertBulkAsync(batch1);

        // Overlapping upsert updates 2026-12-03 and adds 2026-12-04 without creating duplicates
        var batch2 = new[]
        {
            NavRecord.Create("KKP GB THAIESG", new DateOnly(2026, 12, 3), 10.5555m),
            NavRecord.Create("KKP GB THAIESG", new DateOnly(2026, 12, 4), 10.5800m)
        };

        await repo.UpsertBulkAsync(batch2);

        Assert.Equal(4, await repo.CountByFundAsync("KKP GB THAIESG"));
        Assert.Equal(new DateOnly(2026, 12, 4), await repo.GetLatestDateAsync("KKP GB THAIESG"));

        var subRange = await repo.GetRangeAsync(
            "KKP GB THAIESG",
            fromDate: new DateOnly(2026, 12, 2),
            toDate: new DateOnly(2026, 12, 3));

        Assert.Equal(2, subRange.Count);
        Assert.Equal(10.5555m, subRange[1].Nav);
    }

    [Fact]
    public async Task MarketIndicator_And_FundScore_RoundTrip_WorksCorrectly()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var marketRepo = new LiteMarketIndicatorRepository(ctx);
        var scoreRepo = new LiteFundScoreRepository(ctx);

        await marketRepo.UpsertBulkAsync(
        [
            MarketIndicator.Create("usdthb", new DateOnly(2026, 12, 3), 34.10m, 33.90m, 33.05m, 55.2m),
            MarketIndicator.Create("USDTHB", new DateOnly(2026, 12, 4), 34.05m, 33.88m, 33.02m, 54.1m)
        ]);

        var latestFx = await marketRepo.GetLatestAsync("USDTHB");
        Assert.NotNull(latestFx);
        Assert.Equal(new DateOnly(2026, 12, 4), latestFx.Date);
        Assert.Equal(33.02m, latestFx.Sma200);

        var evaluatedAt = new DateTimeOffset(2026, 12, 10, 11, 20, 0, TimeSpan.FromHours(7));
        await scoreRepo.UpsertManyAsync(
        [
            new FundScore
            {
                FundCode = "KKP GB THAIESG",
                EvaluatedAt = evaluatedAt,
                DataDaysCount = 756,
                FinalScore = 88.5m,
                FxRecommendation = "N/A"
            },
            new FundScore
            {
                FundCode = "SCBRMS&P500",
                EvaluatedAt = evaluatedAt,
                DataDaysCount = 756,
                FinalScore = 92.0m,
                FxRecommendation = "Hedged"
            }
        ]);

        var ranked = await scoreRepo.GetAllAsync();
        Assert.Equal(2, ranked.Count);
        Assert.Equal("SCBRMS&P500", ranked[0].FundCode);
        Assert.Equal(evaluatedAt, ranked[0].EvaluatedAt);
    }

    [Fact]
    public async Task TaxLot_EligibleSellDateQuery_FiltersExecutedLotsAccurately()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var lotRepo = new LiteTaxLotRepository(ctx);

        var lot2026 = new TaxLot
        {
            Id = Guid.NewGuid(),
            TaxYear = 2569,
            FundCode = "KKP GB THAIESG",
            Category = FundCategory.ThaiESG_Bond,
            PurchaseDate = new DateOnly(2026, 12, 15),
            AmountThb = 33_419.60m,
            NavAtPurchase = 10.50m,
            Units = 3182.8190m,
            EligibleSellDate = new DateOnly(2031, 12, 15),
            MaturityRuleNote = "Thai ESG 5 ปีวันชนวัน",
            Status = TaxLotStatus.Executed
        };

        var plannedLot = lot2026 with
        {
            Id = Guid.NewGuid(),
            PurchaseDate = new DateOnly(2026, 12, 22),
            EligibleSellDate = new DateOnly(2031, 12, 22),
            Status = TaxLotStatus.Planned
        };

        await lotRepo.UpsertAsync(lot2026);
        await lotRepo.UpsertAsync(plannedLot);

        var beforeMaturity = await lotRepo.GetEligibleToSellOnOrBeforeAsync(new DateOnly(2031, 12, 14));
        Assert.Empty(beforeMaturity);

        var onMaturity = await lotRepo.GetEligibleToSellOnOrBeforeAsync(new DateOnly(2031, 12, 15));
        Assert.Single(onMaturity);
        Assert.Equal(lot2026.Id, onMaturity[0].Id);
    }

    [Fact]
    public async Task DatabaseSeeder_SeedsAllDefaultCollections_AndIsIdempotent()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var profileRepo = new LiteTaxProfileRepository(ctx);
        var fundRepo = new LiteFundMasterRepository(ctx);
        var navRepo = new LiteNavRecordRepository(ctx);
        var marketRepo = new LiteMarketIndicatorRepository(ctx);

        var seeder = new DatabaseSeeder(ctx, profileRepo, fundRepo, navRepo, marketRepo);

        await seeder.SeedAsync();
        await seeder.SeedAsync(); // Second run must not duplicate data

        var profile = await profileRepo.GetActiveProfileAsync(2569);
        Assert.Equal(167_098m, profile.TargetBudget);
        Assert.Equal(40m, profile.EsgSharePct);

        var funds = await fundRepo.GetAllAsync();
        Assert.Equal(8, funds.Count);
        Assert.Equal(2, funds.Count(f => f.Category == FundCategory.ThaiESG_Bond));
        Assert.Equal(2, funds.Count(f => f.Category == FundCategory.ThaiESG_Equity));
        Assert.Equal(2, funds.Count(f => f.Category == FundCategory.RMF_US));
        Assert.Equal(2, funds.Count(f => f.Category == FundCategory.RMF_Global));

        var fullHistoryDays = await navRepo.CountByFundAsync("SCBRMS&P500");
        var partialHistoryDays = await navRepo.CountByFundAsync("K-ESGSI-THAIESG");
        Assert.True(fullHistoryDays > 750);
        Assert.InRange(partialHistoryDays, 500, 650);

        var latestUsdThb = await marketRepo.GetLatestAsync(BenchmarkSymbols.UsdThb);
        Assert.NotNull(latestUsdThb);
        Assert.NotNull(latestUsdThb.Sma200);
        Assert.NotNull(latestUsdThb.Rsi14);
    }
}
