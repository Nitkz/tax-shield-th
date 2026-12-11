using LiteDB;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteNavRecordRepository(LiteDbContext context) : INavRecordRepository
{
    public Task<IReadOnlyList<NavRecord>> GetRangeAsync(
        string fundCode,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        CancellationToken ct = default) =>
        context.ExecuteAsync<IReadOnlyList<NavRecord>>(db =>
        {
            var col = db.GetCollection<NavRecord>(LiteDbContext.NavRecordsCollection);
            var filters = new List<BsonExpression>
            {
                Query.EQ(nameof(NavRecord.FundCode), fundCode.Trim())
            };

            if (fromDate.HasValue)
            {
                filters.Add(Query.GTE(nameof(NavRecord.Date), LiteDbMapperFactory.ToIsoDate(fromDate.Value)));
            }

            if (toDate.HasValue)
            {
                filters.Add(Query.LTE(nameof(NavRecord.Date), LiteDbMapperFactory.ToIsoDate(toDate.Value)));
            }

            var query = filters.Count == 1 ? filters[0] : Query.And(filters.ToArray());
            return col.Find(query).OrderBy(x => x.Date).ToList();
        }, ct);

    public async Task<DateOnly?> GetLatestDateAsync(string fundCode, CancellationToken ct = default)
    {
        var latest = await GetLatestAsync(fundCode, ct).ConfigureAwait(false);
        return latest?.Date;
    }

    public Task<NavRecord?> GetLatestAsync(string fundCode, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<NavRecord>(LiteDbContext.NavRecordsCollection);
            return col.Find(Query.EQ(nameof(NavRecord.FundCode), fundCode.Trim()))
                .OrderByDescending(x => x.Date)
                .FirstOrDefault();
        }, ct);

    public Task<int> CountByFundAsync(string fundCode, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<NavRecord>(LiteDbContext.NavRecordsCollection);
            return col.Count(Query.EQ(nameof(NavRecord.FundCode), fundCode.Trim()));
        }, ct);

    public Task<int> UpsertBulkAsync(IEnumerable<NavRecord> records, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<NavRecord>(LiteDbContext.NavRecordsCollection);
            var normalized = records
                .Select(r => NavRecord.Create(r.FundCode, r.Date, r.Nav))
                .GroupBy(r => r.Id, StringComparer.Ordinal)
                .Select(g => g.Last())
                .ToList();

            if (normalized.Count == 0) return 0;
            col.Upsert(normalized);
            return normalized.Count;
        }, ct);
}
