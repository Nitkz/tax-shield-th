using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Holidays;
using TaxShieldTH.DataCollector.Import;
using TaxShieldTH.DataCollector.Indicators;
using TaxShieldTH.DataCollector.Market;
using TaxShieldTH.DataCollector.Sec;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Tests.DataCollector;

public sealed class DataCollectorTests
{
    [Fact]
    public void TechnicalIndicatorCalculator_ComputesAccurateSma20Sma200AndWilderRsi14()
    {
        var startDate = new DateOnly(2025, 1, 1);
        var bars = Enumerable.Range(0, 210)
            .Select(i => new RawPriceBar(startDate.AddDays(i), 100m + i))
            .ToList();

        var indicators = TechnicalIndicatorCalculator.BuildIndicators("SPX", bars);

        Assert.Equal(210, indicators.Count);
        Assert.Null(indicators[18].Sma20);
        Assert.NotNull(indicators[19].Sma20);
        // Average of 100..119 = 109.5
        Assert.Equal(109.5m, indicators[19].Sma20);

        Assert.Null(indicators[198].Sma200);
        Assert.NotNull(indicators[199].Sma200);
        // Average of 100..299 = 199.5
        Assert.Equal(199.5m, indicators[199].Sma200);

        // Strictly rising series => avgLoss = 0 => RSI14 = 100
        Assert.Equal(100m, indicators[^1].Rsi14);
    }

    [Fact]
    public async Task MarketDataCollector_ParsesYahooJson_AndSkipsHttpWhenCacheIsFresh()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var indicatorRepo = new LiteMarketIndicatorRepository(ctx);

        int httpCalls = 0;
        var asOfDate = new DateOnly(2026, 12, 10); // Latest completed weekday is 2026-12-09
        var yahooJson = BuildSampleYahooChartJson(new DateOnly(2026, 12, 9), barCount: 220);

        var handler = new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref httpCalls);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(yahooJson, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var collector = new MarketDataCollector(
            http,
            indicatorRepo,
            Options.Create(new DataSourcesOptions()),
            NullLogger<MarketDataCollector>.Instance);

        var firstSync = await collector.SyncSymbolAsync(BenchmarkSymbols.Spx, forceRefresh: false, asOfDate: asOfDate);
        Assert.True(firstSync.Succeeded);
        Assert.False(firstSync.UsedCache);
        Assert.Equal(220, firstSync.RecordsUpserted);
        Assert.Equal(1, httpCalls);

        // Second sync on same day must hit LiteDB cache without making a 2nd HTTP call
        var secondSync = await collector.SyncSymbolAsync(BenchmarkSymbols.Spx, forceRefresh: false, asOfDate: asOfDate);
        Assert.True(secondSync.Succeeded);
        Assert.True(secondSync.UsedCache);
        Assert.Equal(0, secondSync.RecordsUpserted);
        Assert.Equal(1, httpCalls);
    }

    [Fact]
    public async Task MarketDataCollector_FallsBackToStooqCsv_WhenYahooFails()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var indicatorRepo = new LiteMarketIndicatorRepository(ctx);

        var stooqCsv = """
            Date,Open,High,Low,Close,Volume
            2026-12-07,197.0,198.0,196.5,197.50,10000
            2026-12-08,197.5,199.0,197.0,198.25,12000
            2026-12-09,198.2,200.0,198.0,199.10,11500
            """;

        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("finance.yahoo.com", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(stooqCsv, Encoding.UTF8, "text/csv")
            };
        });

        using var http = new HttpClient(handler);
        var collector = new MarketDataCollector(
            http,
            indicatorRepo,
            Options.Create(new DataSourcesOptions()),
            NullLogger<MarketDataCollector>.Instance);

        var res = await collector.SyncSymbolAsync(BenchmarkSymbols.MsciWorld, forceRefresh: true, asOfDate: new DateOnly(2026, 12, 10));

        Assert.True(res.Succeeded);
        Assert.Equal(3, res.RecordsUpserted);
        Assert.Contains("Stooq", res.Message);

        var latest = await indicatorRepo.GetLatestAsync(BenchmarkSymbols.MsciWorld);
        Assert.NotNull(latest);
        Assert.Equal(199.10m, latest.Close);
    }

    [Fact]
    public async Task MarketDataCollector_ParsesFrankfurterUsdThbRates()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var indicatorRepo = new LiteMarketIndicatorRepository(ctx);

        var sb = new StringBuilder();
        sb.Append("""{"amount":1.0,"base":"USD","rates":{""");
        var start = new DateOnly(2025, 11, 1);
        var entries = new List<string>();
        for (int i = 0; i < 210; i++)
        {
            var d = start.AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var rate = (33.00m + (i * 0.005m)).ToString("0.0000", CultureInfo.InvariantCulture);
            entries.Add($"\"{d}\":{{\"THB\":{rate}}}");
        }
        sb.Append(string.Join(",", entries));
        sb.Append("}}");

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sb.ToString(), Encoding.UTF8, "application/json")
        });

        using var http = new HttpClient(handler);
        var collector = new MarketDataCollector(
            http,
            indicatorRepo,
            Options.Create(new DataSourcesOptions()),
            NullLogger<MarketDataCollector>.Instance);

        var res = await collector.SyncSymbolAsync(BenchmarkSymbols.UsdThb, forceRefresh: true, asOfDate: new DateOnly(2026, 12, 10));

        Assert.True(res.Succeeded);
        Assert.Equal(210, res.RecordsUpserted);
        Assert.Contains("Frankfurter", res.Message);
    }

    [Fact]
    public async Task SecFundApiClient_SyncsMetadataAndIncrementalNav_PreservingLocalOverrides_AndHandling204()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var fundRepo = new LiteFundMasterRepository(ctx);
        var navRepo = new LiteNavRecordRepository(ctx);

        var cutoffOverride = new DateOnly(2026, 12, 28);
        var seedFund = new FundMaster
        {
            FundCode = "SCBRMS&P500",
            SecProjId = "M0412_2563",
            FundNameTh = "กองทุนเปิดไทยพาณิชย์ หุ้นยูเอส เพื่อการเลี้ยงชีพ",
            AmcName = "บลจ.ไทยพาณิชย์",
            Category = FundCategory.RMF_US,
            BenchmarkSymbol = BenchmarkSymbols.Spx,
            TerPct = 0.85m,
            MasterFundTerPct = 0.03m,
            FxPolicy = FxPolicyType.Dynamic,
            RiskLevel = 5,
            LastTaxOrderDateOverride = cutoffOverride
        };

        await fundRepo.UpsertAsync(seedFund);
        await navRepo.UpsertBulkAsync([NavRecord.Create("SCBRMS&P500", new DateOnly(2026, 12, 7), 22.1000m)]);

        string? capturedHeaderKey = null;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.Headers.TryGetValues(SecFundApiClient.SubscriptionHeaderName, out var vals))
            {
                capturedHeaderKey = vals.FirstOrDefault();
            }

            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/suitability", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""[{"risk_spectrum":"6"}]""");
            }
            if (path.EndsWith("/fee", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""[{"fee_type_desc":"รวมค่าใช้จ่ายทั้งหมด","actual_value":"0.79"}]""");
            }
            if (path.EndsWith("/policy", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""{"fx_risk_policy":"ป้องกันความเสี่ยงทั้งหมดหรือเกือบทั้งหมด (Hedged)"}""");
            }
            if (path.EndsWith("/dailynav/2026-12-08", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""[{"last_val":22.3456}]""");
            }
            if (path.EndsWith("/dailynav/2026-12-09", StringComparison.OrdinalIgnoreCase))
            {
                // Simulate fund holiday returning 204 No Content
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (path.EndsWith("/dailynav/2026-12-10", StringComparison.OrdinalIgnoreCase))
            {
                return JsonOk("""{"last_val":"22.5123"}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var opts = Options.Create(new DataSourcesOptions
        {
            SecApi = new SecApiOptions
            {
                FactsheetSubscriptionKey = "test-factsheet-key",
                DailyInfoSubscriptionKey = "test-daily-key",
                MaxRequestsPerSecond = 20
            }
        });

        using var http = new HttpClient(handler);
        using var secClient = new SecFundApiClient(http, fundRepo, navRepo, opts, NullLogger<SecFundApiClient>.Instance);

        var updatedFund = await secClient.SyncFundMetadataAsync(seedFund);
        Assert.NotNull(updatedFund);
        Assert.Equal(6, updatedFund.RiskLevel);
        Assert.Equal(0.79m, updatedFund.TerPct);
        Assert.Equal(FxPolicyType.Hedged, updatedFund.FxPolicy);
        // Critical: Local MasterFundTerPct and LastTaxOrderDateOverride must remain untouched
        Assert.Equal(0.03m, updatedFund.MasterFundTerPct);
        Assert.Equal(cutoffOverride, updatedFund.LastTaxOrderDateOverride);

        var navSync = await secClient.SyncIncrementalNavAsync(updatedFund, asOfDate: new DateOnly(2026, 12, 10));
        Assert.True(navSync.Succeeded);
        Assert.Equal(2, navSync.RecordsUpserted); // Dec 8 and Dec 10 added; Dec 9 (204) skipped
        Assert.Equal("test-daily-key", capturedHeaderKey);

        Assert.Equal(3, await navRepo.CountByFundAsync("SCBRMS&P500"));
        var latestNav = await navRepo.GetLatestAsync("SCBRMS&P500");
        Assert.Equal(22.5123m, latestNav!.Nav);
    }

    [Fact]
    public async Task CsvNavImportService_ImportsTwoAndThreeColumnFormats_AndReportsInvalidRows()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);
        var navRepo = new LiteNavRecordRepository(ctx);
        var importer = new CsvNavImportService(navRepo);

        var csv3Col = "\uFEFF" + """
            FundCode,Date,Nav
            KKP GB THAIESG,2026-12-08,10.5123
            KKP GB THAIESG,09/12/2569,"10.5300"
            KKP GB THAIESG,invalid-date,10.5500
            """;

        var res1 = await importer.ImportCsvAsync(csv3Col);
        Assert.Equal(3, res1.RowsRead);
        Assert.Equal(2, res1.RecordsUpserted);
        Assert.Equal(1, res1.RowsSkipped);
        Assert.Single(res1.Warnings);

        var latest = await navRepo.GetLatestAsync("KKP GB THAIESG");
        Assert.NotNull(latest);
        Assert.Equal(new DateOnly(2026, 12, 9), latest.Date);
        Assert.Equal(10.5300m, latest.Nav);

        var csv2Col = """
            Date,Nav
            2026-12-08,15.1000
            2026-12-09,15.2200
            """;

        var res2 = await importer.ImportCsvAsync(csv2Col, defaultFundCode: "K-WORLDXRMF");
        Assert.Equal(2, res2.RecordsUpserted);
        Assert.Equal(2, await navRepo.CountByFundAsync("K-WORLDXRMF"));
    }

    [Fact]
    public async Task HolidayCalendarService_CombinesThaiBuiltInAndForeignNagerHolidays()
    {
        var nagerLuJson = """
            [
              { "date": "2026-12-25", "localName": "Chrëschtdag", "name": "Christmas Day" },
              { "date": "2026-12-26", "localName": "Stephansdag", "name": "St. Stephen's Day" }
            ]
            """;

        var handler = new StubHttpMessageHandler(_ => JsonOk(nagerLuJson));
        using var http = new HttpClient(handler);

        var svc = new HolidayCalendarService(
            http,
            Options.Create(new DataSourcesOptions()),
            NullLogger<HolidayCalendarService>.Instance);

        // Dec 10, 2026 is Thai Constitution Day (Thursday) -> Not a business day for ["TH", "LU"]
        Assert.False(await svc.IsBusinessDayAsync(new DateOnly(2026, 12, 10), ["TH", "LU"]));
        // Dec 25, 2026 is Christmas Day (Friday) -> Not a business day for ["TH", "LU"]
        Assert.False(await svc.IsBusinessDayAsync(new DateOnly(2026, 12, 25), ["TH", "LU"]));
        // Dec 15, 2026 is regular Tuesday -> Business day
        Assert.True(await svc.IsBusinessDayAsync(new DateOnly(2026, 12, 15), ["TH", "LU"]));
    }

    private static HttpResponseMessage JsonOk(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static string BuildSampleYahooChartJson(DateOnly endDate, int barCount)
    {
        var start = endDate.AddDays(-(barCount - 1));
        var timestamps = new List<long>(barCount);
        var closes = new List<string>(barCount);

        for (int i = 0; i < barCount; i++)
        {
            var dt = start.AddDays(i).ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
            timestamps.Add(new DateTimeOffset(dt).ToUnixTimeSeconds());
            closes.Add((5000m + (i * 5m)).ToString("0.00", CultureInfo.InvariantCulture));
        }

        return $$"""
            {
              "chart": {
                "result": [
                  {
                    "timestamp": [{{string.Join(",", timestamps)}}],
                    "indicators": {
                      "quote": [
                        {
                          "close": [{{string.Join(",", closes)}}]
                        }
                      ]
                    }
                  }
                ]
              }
            }
            """;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
