using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Models;
using TaxShieldTH.Services.Comparison;
using TaxShieldTH.Services.Scoring;

namespace TaxShieldTH.Tests.Services;

public sealed class TaxFundComparisonServiceTests
{
    [Fact]
    public async Task CompareAsync_ShouldComputeBase100TaxLockupFeeDragAndCorrelation()
    {
        using var stream = new MemoryStream();
        using var db = new LiteDbContext(stream);

        var fundRepo = new LiteFundMasterRepository(db);
        var navRepo = new LiteNavRecordRepository(db);
        var profileRepo = new LiteTaxProfileRepository(db);
        var marketRepo = new LiteMarketIndicatorRepository(db);

        // Investor born 1988-06-15 -> turns 55 on 2043-06-15 (~16.5 years from 2026-12-15)
        // Net income 1,200,000 -> 25% marginal tax bracket -> 25% tax cushion -> break-even 75.00
        await profileRepo.UpsertProfileAsync(new TaxProfile
        {
            Id = 1,
            TaxYear = 2569,
            NetIncomeBeforeDeduction = 1_200_000m,
            BirthDate = new DateOnly(1988, 6, 15)
        });

        var thaiEsg = new FundMaster
        {
            FundCode = "KKP-GB-THAIESG",
            FundNameTh = "เคเคพี พันธบัตรรัฐบาล ไทยเพื่อความยั่งยืน",
            AmcName = "บลจ. เกียรตินาคินภัทร",
            Category = FundCategory.ThaiESG_Bond,
            TaxType = TaxFundType.ThaiESG,
            AssetPolicy = TaxFundAssetPolicy.SovereignAndGovBond,
            TerPct = 0.43m,
            FrontEndFeeActualPct = 0m,
            SwitchingOutFeeActualPct = 0m,
            RiskLevel = 3
        };

        var rmfUs = new FundMaster
        {
            FundCode = "SCBUSA-RMF",
            FundNameTh = "ไทยพาณิชย์ หุ้นยูเอส เพื่อการเลี้ยงชีพ",
            AmcName = "บลจ. ไทยพาณิชย์",
            Category = FundCategory.RMF_US,
            TaxType = TaxFundType.RMF,
            AssetPolicy = TaxFundAssetPolicy.UsEquity,
            TerPct = 0.80m,
            MasterFundTerPct = 0.03m,
            FrontEndFeeActualPct = 1.00m,
            SwitchingOutFeeActualPct = 0.50m,
            FxPolicy = FxPolicyType.Hedged,
            RiskLevel = 6
        };

        await fundRepo.UpsertManyAsync([thaiEsg, rmfUs]);

        // Seed 200 business days ending 2026-12-15
        var endDate = new DateOnly(2026, 12, 15);
        var navRecords = new List<NavRecord>();
        decimal navEsg = 10.00m;
        decimal navRmf = 20.00m;

        for (int i = 200; i >= 0; i--)
        {
            var d = endDate.AddDays(-i);
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            navEsg += 0.002m;
            navRmf += (i % 3 == 0 ? -0.05m : 0.08m);

            navRecords.Add(NavRecord.Create(thaiEsg.FundCode, d, Math.Round(navEsg, 4)));
            navRecords.Add(NavRecord.Create(rmfUs.FundCode, d, Math.Round(navRmf, 4)));
        }

        await navRepo.UpsertBulkAsync(navRecords);

        var service = new TaxFundComparisonService(
            fundRepo,
            navRepo,
            profileRepo,
            marketRepo,
            new TaxShieldCalculator(),
            new QuantMetricsCalculator(),
            new FundScoringEngine());

        var result = await service.CompareAsync(
            [thaiEsg.FundCode, rmfUs.FundCode],
            ComparisonTimeframe.M6,
            asOfDate: endDate);

        Assert.Equal(2, result.FundRows.Count);
        Assert.Equal(2, result.NormalizedSeries.Count);
        Assert.Equal(75.00m, result.TaxBreakEvenFloorIndex);

        // Base-100 start check
        foreach (var series in result.NormalizedSeries)
        {
            Assert.NotEmpty(series.Points);
            Assert.Equal(100.0000m, series.Points[0].NormalizedIndex);
        }

        var esgRow = result.FundRows.Single(r => r.FundCode == thaiEsg.FundCode);
        var rmfRow = result.FundRows.Single(r => r.FundCode == rmfUs.FundCode);

        // Lock-up check: Thai ESG = 5.0y (2031-12-15), RMF = age 55 (2043-06-15)
        Assert.Equal(new DateOnly(2031, 12, 15), esgRow.ProjectedUnlockDate);
        Assert.Equal(5.0m, esgRow.LockupYears);
        Assert.Equal(new DateOnly(2043, 6, 15), rmfRow.ProjectedUnlockDate);
        Assert.True(rmfRow.LockupYears > 15m);

        // 5-year fee drag check: Thai ESG has much lower 5Y fee drag than RMF with 1% front-end + 0.83% TER + 0.5% switch
        Assert.True(esgRow.FiveYearTotalFeeDragThb < rmfRow.FiveYearTotalFeeDragThb);
        Assert.Equal(thaiEsg.FundCode, result.WinnerByMetric[nameof(TaxFundComparisonRow.FiveYearTotalFeeDragThb)]);
        Assert.Equal(thaiEsg.FundCode, result.WinnerByMetric[nameof(TaxFundComparisonRow.LockupYears)]);

        // Correlation entry exists
        Assert.Single(result.Correlations);
    }
}
