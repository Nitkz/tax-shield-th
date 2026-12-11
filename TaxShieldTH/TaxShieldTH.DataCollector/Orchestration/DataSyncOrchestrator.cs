using Microsoft.Extensions.Options;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.DataCollector.Orchestration;

public sealed class DataSyncOrchestrator(
    IMarketDataCollector marketDataCollector,
    ISecFundApiClient secFundApiClient,
    IFundMasterRepository fundMasterRepository,
    IHolidayCalendarService holidayCalendarService,
    IOptions<DataSourcesOptions> options) : IDataSyncOrchestrator
{
    public string ActiveDataMode
    {
        get
        {
            var hasSec = secFundApiClient.IsFactsheetConfigured || secFundApiClient.IsDailyInfoConfigured;
            var hasBot = !string.IsNullOrWhiteSpace(options.Value.BotApi.ApiKey);
            return (hasSec, hasBot) switch
            {
                (true, true) => "Live SEC + BOT API",
                (true, false) => "Live SEC API + Zero-Key FX",
                (false, true) => "Zero-Key Fund Seed + Live BOT API",
                _ => "Zero-Key Mode (Yahoo/ECB + Local Seed)"
            };
        }
    }

    public async Task<DataSyncReport> SyncAllAsync(
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default)
    {
        var items = new List<DataSyncItemResult>();
        var warnings = new List<string>();
        var refDate = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

        // 1. Sync global & Thai market indices + USD/THB
        var marketResults = await marketDataCollector.SyncAllMarketsAsync(forceRefresh, refDate, ct).ConfigureAwait(false);
        items.AddRange(marketResults);

        foreach (var failed in marketResults.Where(x => !x.Succeeded))
        {
            warnings.Add(failed.Message);
        }

        // 2. Pre-warm holiday calendars for TH, US, LU
        foreach (var country in new[] { "TH", "US", "LU" })
        {
            var holidays = await holidayCalendarService.GetHolidaysAsync(refDate.Year, country, ct).ConfigureAwait(false);
            items.Add(new DataSyncItemResult(
                $"HOLIDAYS:{country}",
                Succeeded: holidays.Count > 0,
                UsedCache: true,
                RecordsUpserted: 0,
                Message: $"โหลดปฏิทินวันหยุด {country} ปี {refDate.Year} ({holidays.Count} วัน)"));
        }

        // 3. Optional SEC Thailand Metadata & Incremental NAV sync
        if (secFundApiClient.IsFactsheetConfigured || secFundApiClient.IsDailyInfoConfigured)
        {
            var funds = await fundMasterRepository.GetAllAsync(ct).ConfigureAwait(false);
            foreach (var fund in funds)
            {
                if (secFundApiClient.IsFactsheetConfigured)
                {
                    await secFundApiClient.SyncFundMetadataAsync(fund, ct).ConfigureAwait(false);
                }

                if (secFundApiClient.IsDailyInfoConfigured)
                {
                    var navRes = await secFundApiClient.SyncIncrementalNavAsync(fund, refDate, ct).ConfigureAwait(false);
                    items.Add(navRes);
                }
            }
        }
        else
        {
            items.Add(new DataSyncItemResult(
                "SEC_FUND_API",
                Succeeded: true,
                UsedCache: true,
                RecordsUpserted: 0,
                Message: "ทำงานในโหมด Zero-Key (ใช้ข้อมูลกองทุนจาก LiteDB Seed / CSV Importer)"));
        }

        return new DataSyncReport(
            SyncedAt: DateTimeOffset.Now,
            ActiveMode: ActiveDataMode,
            Items: items,
            Warnings: warnings);
    }
}
