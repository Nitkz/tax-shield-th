using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Sec;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Tests.DataCollector;

public sealed class TaxFundCatalogTests
{
    [Theory]
    [InlineData("RG", "KKP GB THAIESG", "กองทุนเปิดเคเคพี พันธบัตรรัฐบาล ไทยเพื่อความยั่งยืน", "", true, TaxFundType.ThaiESG, TaxFundAssetPolicy.SovereignAndGovBond)]
    [InlineData("RG", "SCBUSA-RMF", "กองทุนเปิดไทยพาณิชย์ หุ้นยูเอส เพื่อการเลี้ยงชีพ", "", true, TaxFundType.RMF, TaxFundAssetPolicy.UsEquity)]
    [InlineData("RG", "BGOLDRMF", "กองทุนเปิดบัวหลวงโกลด์เพื่อการเลี้ยงชีพ", "", true, TaxFundType.RMF, TaxFundAssetPolicy.GoldAndAlternative)]
    [InlineData("RG", "K-TECH-RMF", "กองทุนเปิดเค เทคโนโลยี เพื่อการเลี้ยงชีพ", "", true, TaxFundType.RMF, TaxFundAssetPolicy.TechAndThematic)]
    [InlineData("RG", "K-ESG-EQUITY", "กองทุนเปิดเค หุ้นยั่งยืน", "K Sustainable Equity", false, TaxFundType.ThaiESG, TaxFundAssetPolicy.SovereignAndGovBond)]
    [InlineData("RG", "K-LTF", "กองทุนเปิดเค หุ้นระยะยาว", "", false, TaxFundType.ThaiESG, TaxFundAssetPolicy.SovereignAndGovBond)]
    [InlineData("RG", "SCBS&P500-SSF", "กองทุนเปิดไทยพาณิชย์ S&P500 SSF", "", false, TaxFundType.ThaiESG, TaxFundAssetPolicy.SovereignAndGovBond)]
    [InlineData("CA", "OLD-RMF", "กองทุนปิดแล้ว เพื่อการเลี้ยงชีพ", "", false, TaxFundType.ThaiESG, TaxFundAssetPolicy.SovereignAndGovBond)]
    public void TaxFundClassifier_ShouldFilterAndClassifyStrictly(
        string status,
        string abbr,
        string nameTh,
        string nameEn,
        bool expectedMatch,
        TaxFundType expectedTaxType,
        TaxFundAssetPolicy expectedPolicy)
    {
        var matched = TaxFundClassifier.TryClassify(status, abbr, nameTh, nameEn, out var taxType, out var policy);

        Assert.Equal(expectedMatch, matched);
        if (expectedMatch)
        {
            Assert.Equal(expectedTaxType, taxType);
            Assert.Equal(expectedPolicy, policy);
        }
    }

    [Fact]
    public async Task LiteTaxFundCatalogRepository_ShouldSearchFilterAndPaginate()
    {
        using var dbStream = new MemoryStream();
        using var db = new LiteDbContext(dbStream);
        var repo = new LiteTaxFundCatalogRepository(db);

        await repo.UpsertManyAsync(
        [
            new TaxFundCatalogItem
            {
                ProjId = "M0001_2567",
                FundCode = "KKP GB THAIESG",
                FundNameTh = "เคเคพี พันธบัตรรัฐบาล ไทยเพื่อความยั่งยืน",
                AmcUniqueId = "KKP",
                AmcNameTh = "บลจ. เกียรตินาคินภัทร",
                TaxType = TaxFundType.ThaiESG,
                AssetPolicy = TaxFundAssetPolicy.SovereignAndGovBond
            },
            new TaxFundCatalogItem
            {
                ProjId = "M0002_2565",
                FundCode = "SCBUSA-RMF",
                FundNameTh = "ไทยพาณิชย์ หุ้นยูเอส เพื่อการเลี้ยงชีพ",
                AmcUniqueId = "SCBAM",
                AmcNameTh = "บลจ. ไทยพาณิชย์",
                TaxType = TaxFundType.RMF,
                AssetPolicy = TaxFundAssetPolicy.UsEquity
            },
            new TaxFundCatalogItem
            {
                ProjId = "M0003_2564",
                FundCode = "K-GOLD-RMF",
                FundNameTh = "เค โกลด์ เพื่อการเลี้ยงชีพ",
                AmcUniqueId = "KASSET",
                AmcNameTh = "บลจ. กสิกรไทย",
                TaxType = TaxFundType.RMF,
                AssetPolicy = TaxFundAssetPolicy.GoldAndAlternative
            }
        ]);

        Assert.Equal(3, await repo.CountAsync());

        var (rmfItems, rmfCount) = await repo.SearchAsync(taxType: TaxFundType.RMF);
        Assert.Equal(2, rmfCount);
        Assert.Equal(2, rmfItems.Count);

        var (usItems, usCount) = await repo.SearchAsync(keyword: "SCBUSA", assetPolicy: TaxFundAssetPolicy.UsEquity);
        Assert.Equal(1, usCount);
        Assert.Equal("M0002_2565", usItems[0].ProjId);

        var amcs = await repo.GetAmcsAsync();
        Assert.Equal(3, amcs.Count);
    }

    [Fact]
    public async Task SecFundApiClient_ShouldSyncTaxCatalogAndDeepSyncFund()
    {
        using var dbStream = new MemoryStream();
        using var db = new LiteDbContext(dbStream);
        var fundRepo = new LiteFundMasterRepository(db);
        var navRepo = new LiteNavRecordRepository(db);
        var catalogRepo = new LiteTaxFundCatalogRepository(db);

        var handler = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.Equals("/FundFactsheet/fund/amc", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""[{"unique_id":"AMC1","name_th":"บลจ. ทดสอบ"}]""");
            }
            if (path.Equals("/FundFactsheet/fund/amc/AMC1", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""
                [
                  {"proj_id":"M100_2567","proj_abbr_name":"TEST-THAIESG","proj_name_th":"ทดสอบ ไทยเพื่อความยั่งยืน","fund_status":"RG","regis_date":"2024-01-15"},
                  {"proj_id":"M200_2565","proj_abbr_name":"TEST-USA-RMF","proj_name_th":"ทดสอบ หุ้นสหรัฐ เพื่อการเลี้ยงชีพ","fund_status":"RG","regis_date":"2022-05-10"},
                  {"proj_id":"M300_2560","proj_abbr_name":"TEST-GENERAL","proj_name_th":"กองทุนทั่วไป","fund_status":"RG"},
                  {"proj_id":"M400_2559","proj_abbr_name":"TEST-CLOSED-RMF","proj_name_th":"ปิดแล้ว เพื่อการเลี้ยงชีพ","fund_status":"CA"}
                ]
                """);
            }
            if (path.EndsWith("/suitability", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""{"risk_spectrum":"RS6"}""");
            }
            if (path.EndsWith("/fee", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""
                [
                  {"fee_type_desc":"ค่าใช้จ่ายรวม (Total Expense Ratio)","actual_value":0.85},
                  {"fee_type_desc":"ค่าธรรมเนียมการขาย (Front-end Fee)","actual_value":0.50}
                ]
                """);
            }
            if (path.EndsWith("/policy", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""{"fx_risk_policy":"ป้องกันความเสี่ยงทั้งหมด (Hedged)"}""");
            }
            if (path.Contains("/dailynav/2026-12-10", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""{"last_val":15.25}""");
            }
            if (path.Contains("/dailynav/", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var opts = Options.Create(new DataSourcesOptions
        {
            SecApi = new SecApiOptions
            {
                FactsheetSubscriptionKey = "test-factsheet",
                DailyInfoSubscriptionKey = "test-daily",
                MaxRequestsPerSecond = 20,
                MaxIncrementalDaysPerSync = 5
            }
        });

        using var http = new HttpClient(handler);
        using var secClient = new SecFundApiClient(
            http,
            fundRepo,
            navRepo,
            opts,
            NullLogger<SecFundApiClient>.Instance,
            catalogRepository: catalogRepo);

        var catalogRes = await secClient.SyncAllThaiTaxFundsCatalogAsync();
        Assert.True(catalogRes.Succeeded);
        Assert.Equal(2, catalogRes.RecordsUpserted);

        var deepSynced = await secClient.DeepSyncTaxFundAsync("M200_2565", new DateOnly(2026, 12, 10));
        Assert.NotNull(deepSynced);
        Assert.Equal("TEST-USA-RMF", deepSynced.FundCode);
        Assert.Equal(0.85m, deepSynced.TerPct);
        Assert.Equal(0.50m, deepSynced.FrontEndFeeActualPct);
        Assert.Equal(FxPolicyType.Hedged, deepSynced.FxPolicy);

        var catalogEntry = await catalogRepo.GetByProjIdAsync("M200_2565");
        Assert.NotNull(catalogEntry);
        Assert.True(catalogEntry.IsInActiveScreener);
        Assert.True(catalogEntry.IsDeepSynced);

        var navs = await navRepo.GetRangeAsync("TEST-USA-RMF", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 10));
        Assert.Single(navs);
        Assert.Equal(15.25m, navs[0].Nav);
    }

    private static HttpResponseMessage JsonOk(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
