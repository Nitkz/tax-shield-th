using LiteDB;
using Microsoft.Extensions.Options;
using TaxShieldTH.Data.Configuration;
using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.Data.Context;

public sealed class LiteDbContext : IDisposable
{
    public const string TaxProfilesCollection = "tax_profiles";
    public const string FundMastersCollection = "fund_masters";
    public const string NavRecordsCollection = "nav_records";
    public const string MarketIndicatorsCollection = "market_indicators";
    public const string FundScoresCollection = "fund_scores";
    public const string TaxLotsCollection = "tax_lots";
    public const string TaxFundCatalogCollection = "tax_fund_catalog";

    private readonly LiteDatabase _database;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public BsonMapper Mapper { get; }

    public LiteDbContext(IOptions<LiteDbOptions> options)
        : this(ResolveConnectionString(options.Value.DatabasePath))
    {
    }

    public LiteDbContext(string connectionString)
    {
        Mapper = LiteDbMapperFactory.Create();
        _database = new LiteDatabase(connectionString, Mapper);
        EnsureIndexes();
    }

    public LiteDbContext(Stream stream)
    {
        Mapper = LiteDbMapperFactory.Create();
        _database = new LiteDatabase(stream, Mapper);
        EnsureIndexes();
    }

    public Task<T> ExecuteWriteAsync<T>(Func<LiteDatabase, T> writeOperation, CancellationToken ct = default) =>
        ExecuteAsync(writeOperation, ct);

    public Task ExecuteWriteAsync(Action<LiteDatabase> writeOperation, CancellationToken ct = default) =>
        ExecuteAsync(writeOperation, ct);

    public async Task<T> ExecuteAsync<T>(Func<LiteDatabase, T> operation, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return operation(_database);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ExecuteAsync(Action<LiteDatabase> operation, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            operation(_database);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureIndexes()
    {
        var profiles = _database.GetCollection<TaxProfile>(TaxProfilesCollection);
        profiles.EnsureIndex(x => x.TaxYear);

        var funds = _database.GetCollection<FundMaster>(FundMastersCollection);
        funds.EnsureIndex(x => x.FundCode);
        funds.EnsureIndex(x => x.Category);

        var navs = _database.GetCollection<NavRecord>(NavRecordsCollection);
        navs.EnsureIndex(x => x.FundCode);
        navs.EnsureIndex(x => x.Date);

        var indicators = _database.GetCollection<MarketIndicator>(MarketIndicatorsCollection);
        indicators.EnsureIndex(x => x.Symbol);
        indicators.EnsureIndex(x => x.Date);

        var scores = _database.GetCollection<FundScore>(FundScoresCollection);
        scores.EnsureIndex(x => x.FundCode);
        scores.EnsureIndex(x => x.FinalScore);

        var lots = _database.GetCollection<TaxLot>(TaxLotsCollection);
        lots.EnsureIndex(x => x.TaxYear);
        lots.EnsureIndex(x => x.FundCode);
        lots.EnsureIndex(x => x.Status);

        var catalog = _database.GetCollection<TaxFundCatalogItem>(TaxFundCatalogCollection);
        catalog.EnsureIndex(x => x.FundCode);
        catalog.EnsureIndex(x => x.AmcUniqueId);
        catalog.EnsureIndex(x => x.TaxType);
        catalog.EnsureIndex(x => x.AssetPolicy);
        lots.EnsureIndex(x => x.EligibleSellDate);
    }

    private static string ResolveConnectionString(string databasePath)
    {
        if (databasePath.Contains('=', StringComparison.Ordinal))
        {
            return databasePath;
        }

        var fullPath = Path.IsPathRooted(databasePath)
            ? databasePath
            : Path.Combine(AppContext.BaseDirectory, databasePath);

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        return $"Filename={fullPath};Connection=direct";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _database.Dispose();
        _gate.Dispose();
    }
}
