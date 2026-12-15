using Microsoft.Extensions.Caching.Memory;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteTaxFundCatalogRepository(
    LiteDbContext context,
    IMemoryCache? memoryCache = null) : ITaxFundCatalogRepository
{
    private const string AllCatalogCacheKey = "tax_fund_catalog:all";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);

    public async Task<IReadOnlyList<TaxFundCatalogItem>> GetAllAsync(CancellationToken ct = default)
    {
        if (memoryCache is not null && memoryCache.TryGetValue<IReadOnlyList<TaxFundCatalogItem>>(AllCatalogCacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var loaded = await context.ExecuteAsync<IReadOnlyList<TaxFundCatalogItem>>(db =>
        {
            var col = db.GetCollection<TaxFundCatalogItem>(LiteDbContext.TaxFundCatalogCollection);
            return col.FindAll()
                .OrderBy(x => x.TaxType)
                .ThenBy(x => x.FundCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct).ConfigureAwait(false);

        memoryCache?.Set(AllCatalogCacheKey, loaded, CacheDuration);
        return loaded;
    }

    public async Task<TaxFundCatalogItem?> GetByProjIdAsync(string projId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projId)) return null;
        var trimmed = projId.Trim();

        var all = await GetAllAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(x => x.ProjId.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<TaxFundCatalogItem?> GetByFundCodeAsync(string fundCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fundCode)) return null;
        var trimmed = fundCode.Trim();

        var all = await GetAllAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(x => x.FundCode.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<(IReadOnlyList<TaxFundCatalogItem> Items, int TotalCount)> SearchAsync(
        string? keyword = null,
        TaxFundType? taxType = null,
        TaxFundAssetPolicy? assetPolicy = null,
        string? amcUniqueId = null,
        int skip = 0,
        int take = 50,
        CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct).ConfigureAwait(false);
        IEnumerable<TaxFundCatalogItem> query = all;

        if (taxType.HasValue)
        {
            query = query.Where(x => x.TaxType == taxType.Value);
        }

        if (assetPolicy.HasValue)
        {
            query = query.Where(x => x.AssetPolicy == assetPolicy.Value);
        }

        if (!string.IsNullOrWhiteSpace(amcUniqueId))
        {
            var amcTrimmed = amcUniqueId.Trim();
            query = query.Where(x => x.AmcUniqueId.Equals(amcTrimmed, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var kw = keyword.Trim();
            query = query.Where(x =>
                x.FundCode.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.FundNameTh.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.FundNameEn.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.AmcNameTh.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.ProjId.Contains(kw, StringComparison.OrdinalIgnoreCase));
        }

        var filtered = query.ToList();
        var total = filtered.Count;
        var page = filtered
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(take, 1, 200))
            .ToList();

        return (page, total);
    }

    public async Task<IReadOnlyList<(string AmcUniqueId, string AmcNameTh)>> GetAmcsAsync(CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct).ConfigureAwait(false);
        return all
            .Where(x => !string.IsNullOrWhiteSpace(x.AmcUniqueId))
            .GroupBy(x => x.AmcUniqueId, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().AmcUniqueId, g.First().AmcNameTh))
            .OrderBy(x => x.AmcNameTh, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
    {
        var all = await GetAllAsync(ct).ConfigureAwait(false);
        return all.Count;
    }

    public async Task UpsertAsync(TaxFundCatalogItem item, CancellationToken ct = default)
    {
        await context.ExecuteWriteAsync(db =>
        {
            var col = db.GetCollection<TaxFundCatalogItem>(LiteDbContext.TaxFundCatalogCollection);
            col.Upsert(item with
            {
                ProjId = item.ProjId.Trim(),
                FundCode = item.FundCode.Trim()
            });
        }, ct).ConfigureAwait(false);

        memoryCache?.Remove(AllCatalogCacheKey);
    }

    public async Task UpsertManyAsync(IEnumerable<TaxFundCatalogItem> items, CancellationToken ct = default)
    {
        await context.ExecuteWriteAsync(db =>
        {
            var col = db.GetCollection<TaxFundCatalogItem>(LiteDbContext.TaxFundCatalogCollection);
            var normalized = items
                .Where(x => !string.IsNullOrWhiteSpace(x.ProjId))
                .Select(x => x with
                {
                    ProjId = x.ProjId.Trim(),
                    FundCode = x.FundCode.Trim()
                })
                .ToList();
            if (normalized.Count > 0)
            {
                col.Upsert(normalized);
            }
        }, ct).ConfigureAwait(false);

        memoryCache?.Remove(AllCatalogCacheKey);
    }
}
