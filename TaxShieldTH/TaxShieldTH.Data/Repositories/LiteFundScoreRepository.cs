using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteFundScoreRepository(LiteDbContext context) : IFundScoreRepository
{
    public Task<IReadOnlyList<FundScore>> GetAllAsync(CancellationToken ct = default) =>
        context.ExecuteAsync<IReadOnlyList<FundScore>>(db =>
        {
            var col = db.GetCollection<FundScore>(LiteDbContext.FundScoresCollection);
            return col.FindAll()
                .OrderByDescending(x => x.FinalScore)
                .ThenBy(x => x.FundCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct);

    public Task<FundScore?> GetByFundCodeAsync(string fundCode, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            if (string.IsNullOrWhiteSpace(fundCode)) return null;
            var col = db.GetCollection<FundScore>(LiteDbContext.FundScoresCollection);
            return col.FindById(fundCode.Trim());
        }, ct);

    public Task UpsertManyAsync(IEnumerable<FundScore> scores, CancellationToken ct = default) =>
        context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<FundScore>(LiteDbContext.FundScoresCollection);
            var normalized = scores.Select(s => s with { FundCode = s.FundCode.Trim() }).ToList();
            col.Upsert(normalized);
        }, ct);

    public Task DeleteByFundCodeAsync(string fundCode, CancellationToken ct = default) =>
        context.ExecuteWriteAsync(db =>
        {
            if (string.IsNullOrWhiteSpace(fundCode)) return;
            var col = db.GetCollection<FundScore>(LiteDbContext.FundScoresCollection);
            col.Delete(fundCode.Trim());
        }, ct);
}
