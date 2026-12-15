using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Domain.Interfaces;

public interface IMarketDataCollector
{
    Task<IReadOnlyList<DataSyncItemResult>> SyncAllMarketsAsync(
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default);

    Task<DataSyncItemResult> SyncSymbolAsync(
        string symbol,
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default);
}

public interface ISecFundApiClient
{
    bool IsFactsheetConfigured { get; }
    bool IsDailyInfoConfigured { get; }

    Task<FundMaster?> SyncFundMetadataAsync(FundMaster fund, CancellationToken ct = default);

    Task<DataSyncItemResult> SyncIncrementalNavAsync(
        FundMaster fund,
        DateOnly? asOfDate = null,
        CancellationToken ct = default);

    Task<DataSyncItemResult> SyncAllThaiTaxFundsCatalogAsync(CancellationToken ct = default);

    Task<DataSyncItemResult> SyncAllThaiTaxFundsCatalogAsync(
        IProgress<CatalogSyncProgress>? progress,
        CancellationToken ct = default);

    Task<FundMaster?> DeepSyncTaxFundAsync(
        string fundCodeOrProjId,
        DateOnly? asOfDate = null,
        CancellationToken ct = default);
}

public interface ICsvNavImportService
{
    Task<CsvImportResult> ImportCsvAsync(
        string csvContent,
        string? defaultFundCode = null,
        CancellationToken ct = default);

    Task<CsvImportResult> ImportCsvAsync(
        Stream csvStream,
        string? defaultFundCode = null,
        CancellationToken ct = default);
}

public interface IHolidayCalendarService
{
    Task<IReadOnlyList<HolidayEntry>> GetHolidaysAsync(
        int year,
        string countryCode,
        CancellationToken ct = default);

    Task<IReadOnlySet<DateOnly>> GetHolidayDatesAsync(
        int year,
        IEnumerable<string> countryCodes,
        CancellationToken ct = default);

    Task<bool> IsBusinessDayAsync(
        DateOnly date,
        IEnumerable<string> countryCodes,
        CancellationToken ct = default);
}

public interface IDataSyncOrchestrator
{
    string ActiveDataMode { get; }

    Task<DataSyncReport> SyncAllAsync(
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default);

    Task<DataSyncReport> SyncAllAsync(
        bool forceRefresh,
        DateOnly? asOfDate,
        IProgress<MarketSyncProgress>? progress,
        CancellationToken ct = default);
}
