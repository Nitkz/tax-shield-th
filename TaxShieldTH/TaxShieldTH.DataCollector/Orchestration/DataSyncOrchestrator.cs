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
                (false, true) => "Manual/CSV Funds + Live BOT API",
                _ => "Zero-Key Mode (Yahoo/ECB + Manual/CSV)"
            };
        }
    }

    public Task<DataSyncReport> SyncAllAsync(
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default) =>
        SyncAllAsync(forceRefresh, asOfDate, progress: null, ct);

    public async Task<DataSyncReport> SyncAllAsync(
        bool forceRefresh,
        DateOnly? asOfDate,
        IProgress<MarketSyncProgress>? progress,
        CancellationToken ct = default)
    {
        var items = new List<DataSyncItemResult>();
        var warnings = new List<string>();
        var refDate = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var hasSec = secFundApiClient.IsFactsheetConfigured || secFundApiClient.IsDailyInfoConfigured;
        var funds = hasSec ? await fundMasterRepository.GetAllAsync(ct).ConfigureAwait(false) : [];
        int totalSteps = 2 + funds.Count + 1;
        int currentStep = 1;

        progress?.Report(new MarketSyncProgress(currentStep, totalSteps, "MARKETS", false, true, ActiveDataMode, 0, "กำลังซิงก์ดัชนีตลาดโลก/ไทย และ USD/THB...", warnings));

        // 1. Sync global & Thai market indices + USD/THB
        var marketResults = await marketDataCollector.SyncAllMarketsAsync(forceRefresh, refDate, ct).ConfigureAwait(false);
        items.AddRange(marketResults);

        foreach (var failed in marketResults.Where(x => !x.Succeeded))
        {
            warnings.Add(failed.Message);
        }

        currentStep++;
        progress?.Report(new MarketSyncProgress(currentStep, totalSteps, "HOLIDAYS", false, true, ActiveDataMode, items.Sum(x => x.RecordsUpserted), "กำลังโหลดปฏิทินวันหยุด TH / US / LU...", warnings));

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
        if (hasSec)
        {
            for (int i = 0; i < funds.Count; i++)
            {
                var fund = funds[i];
                currentStep++;
                progress?.Report(new MarketSyncProgress(
                    currentStep,
                    totalSteps,
                    fund.FundCode,
                    false,
                    true,
                    ActiveDataMode,
                    items.Sum(x => x.RecordsUpserted),
                    $"กำลังซิงก์ข้อมูล & NAV กองทุน {fund.FundCode} ({i + 1}/{funds.Count})...",
                    warnings));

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
                Message: "ทำงานในโหมด Zero-Key (ใช้ข้อมูลกองทุนจากการเพิ่มเอง / CSV Importer)"));
        }

        return new DataSyncReport(
            SyncedAt: DateTimeOffset.Now,
            ActiveMode: ActiveDataMode,
            Items: items,
            Warnings: warnings);
    }
}
