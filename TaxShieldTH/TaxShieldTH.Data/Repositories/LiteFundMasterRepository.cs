using LiteDB;
using Microsoft.Extensions.Caching.Memory;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteFundMasterRepository(
    LiteDbContext context,
    IMemoryCache? memoryCache = null) : IFundMasterRepository
{
    private const string AllFundsCacheKey = "fund_masters:all";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);

    public async Task<IReadOnlyList<FundMaster>> GetAllAsync(CancellationToken ct = default)
    {
        if (memoryCache is not null && memoryCache.TryGetValue<IReadOnlyList<FundMaster>>(AllFundsCacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var loaded = await context.ExecuteAsync<IReadOnlyList<FundMaster>>(db =>
        {
            var col = db.GetCollection<FundMaster>(LiteDbContext.FundMastersCollection);
            return col.FindAll()
                .OrderBy(x => x.Category)
                .ThenBy(x => x.FundCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct).ConfigureAwait(false);

        memoryCache?.Set(AllFundsCacheKey, loaded, CacheDuration);
        return loaded;
    }

    public async Task<FundMaster?> GetByCodeAsync(string fundCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fundCode)) return null;
        var trimmed = fundCode.Trim();

        if (memoryCache is not null && memoryCache.TryGetValue<IReadOnlyList<FundMaster>>(AllFundsCacheKey, out var cached) && cached is not null)
        {
            return cached.FirstOrDefault(f => f.FundCode.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        return await context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<FundMaster>(LiteDbContext.FundMastersCollection);
            return col.FindById(trimmed);
        }, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FundMaster>> GetByCategoryAsync(FundCategory category, CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct).ConfigureAwait(false);
        return all.Where(f => f.Category == category).ToList();
    }

    public async Task UpsertAsync(FundMaster fund, CancellationToken ct = default)
    {
        await context.ExecuteWriteAsync(db =>
        {
            var col = db.GetCollection<FundMaster>(LiteDbContext.FundMastersCollection);
            col.Upsert(fund with { FundCode = fund.FundCode.Trim() });
        }, ct).ConfigureAwait(false);

        memoryCache?.Remove(AllFundsCacheKey);
    }

    public async Task UpsertManyAsync(IEnumerable<FundMaster> funds, CancellationToken ct = default)
    {
        await context.ExecuteWriteAsync(db =>
        {
            var col = db.GetCollection<FundMaster>(LiteDbContext.FundMastersCollection);
            var normalized = funds.Select(f => f with { FundCode = f.FundCode.Trim() }).ToList();
            col.Upsert(normalized);
        }, ct).ConfigureAwait(false);

        memoryCache?.Remove(AllFundsCacheKey);
    }

    public async Task<bool> DeleteAsync(string fundCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fundCode)) return false;
        var trimmed = fundCode.Trim();

        var deleted = await context.ExecuteWriteAsync(db =>
        {
            var col = db.GetCollection<FundMaster>(LiteDbContext.FundMastersCollection);
            return col.Delete(trimmed);
        }, ct).ConfigureAwait(false);

        memoryCache?.Remove(AllFundsCacheKey);
        return deleted;
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        if (memoryCache is not null && memoryCache.TryGetValue<IReadOnlyList<FundMaster>>(AllFundsCacheKey, out var cached) && cached is not null)
        {
            return cached.Count;
        }

        return await context.ExecuteAsync(db =>
            db.GetCollection<FundMaster>(LiteDbContext.FundMastersCollection).Count(), ct).ConfigureAwait(false);
    }
}
