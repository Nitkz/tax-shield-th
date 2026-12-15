namespace TaxShieldTH.Domain.Models;

public sealed record DataSyncItemResult(
    string SourceName,
    bool Succeeded,
    bool UsedCache,
    int RecordsUpserted,
    string Message);

public sealed record DataSyncReport(
    DateTimeOffset SyncedAt,
    string ActiveMode,
    IReadOnlyList<DataSyncItemResult> Items,
    IReadOnlyList<string> Warnings)
{
    public int TotalRecordsUpserted => Items.Sum(x => x.RecordsUpserted);
    public bool AllSucceeded => Items.All(x => x.Succeeded);
}

public sealed record CsvImportResult(
    int RowsRead,
    int RecordsUpserted,
    int RowsSkipped,
    IReadOnlyList<string> Warnings);

public sealed record CatalogSyncProgress(
    int PageNumber,
    int TotalProfilesScanned,
    int TaxFundsMatched,
    int AmcsDiscovered,
    bool IsCompleted,
    bool Succeeded,
    string Message);

public sealed record MarketSyncProgress(
    int CurrentStep,
    int TotalSteps,
    string CurrentTarget,
    bool IsCompleted,
    bool Succeeded,
    string ActiveMode,
    int TotalRecordsUpserted,
    string Message,
    IReadOnlyList<string> Warnings);
