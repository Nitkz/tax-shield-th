using LiteDB;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteMarketIndicatorRepository(LiteDbContext context) : IMarketIndicatorRepository
{
    public Task<IReadOnlyList<MarketIndicator>> GetRangeAsync(
        string symbol,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        CancellationToken ct = default) =>
        context.ExecuteAsync<IReadOnlyList<MarketIndicator>>(db =>
        {
            var col = db.GetCollection<MarketIndicator>(LiteDbContext.MarketIndicatorsCollection);
            var normalizedSymbol = symbol.Trim().ToUpperInvariant();
            var filters = new List<BsonExpression>
            {
                Query.EQ(nameof(MarketIndicator.Symbol), normalizedSymbol)
            };

            if (fromDate.HasValue)
            {
                filters.Add(Query.GTE(nameof(MarketIndicator.Date), LiteDbMapperFactory.ToIsoDate(fromDate.Value)));
            }

            if (toDate.HasValue)
            {
                filters.Add(Query.LTE(nameof(MarketIndicator.Date), LiteDbMapperFactory.ToIsoDate(toDate.Value)));
            }

            var query = filters.Count == 1 ? filters[0] : Query.And(filters.ToArray());
            return col.Find(query).OrderBy(x => x.Date).ToList();
        }, ct);

    public Task<MarketIndicator?> GetLatestAsync(string symbol, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<MarketIndicator>(LiteDbContext.MarketIndicatorsCollection);
            var normalizedSymbol = symbol.Trim().ToUpperInvariant();
            return col.Find(Query.EQ(nameof(MarketIndicator.Symbol), normalizedSymbol))
                .OrderByDescending(x => x.Date)
                .FirstOrDefault();
        }, ct);

    public async Task<DateOnly?> GetLatestDateAsync(string symbol, CancellationToken ct = default)
    {
        var latest = await GetLatestAsync(symbol, ct).ConfigureAwait(false);
        return latest?.Date;
    }

    public Task<int> CountBySymbolAsync(string symbol, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<MarketIndicator>(LiteDbContext.MarketIndicatorsCollection);
            return col.Count(Query.EQ(nameof(MarketIndicator.Symbol), symbol.Trim().ToUpperInvariant()));
        }, ct);

    public Task<int> UpsertBulkAsync(IEnumerable<MarketIndicator> indicators, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<MarketIndicator>(LiteDbContext.MarketIndicatorsCollection);
            var normalized = indicators
                .Select(i => MarketIndicator.Create(i.Symbol, i.Date, i.Close, i.Sma20, i.Sma200, i.Rsi14))
                .GroupBy(i => i.Id, StringComparer.Ordinal)
                .Select(g => g.Last())
                .ToList();

            if (normalized.Count == 0) return 0;
            col.Upsert(normalized);
            return normalized.Count;
        }, ct);
}
