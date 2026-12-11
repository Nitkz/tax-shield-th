using LiteDB;
using Microsoft.Extensions.Caching.Memory;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Repositories;

public sealed class LiteTaxProfileRepository(
    LiteDbContext context,
    IMemoryCache? memoryCache = null) : ITaxProfileRepository
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(30);

    public async Task<TaxProfile> GetActiveProfileAsync(int taxYear = 2569, CancellationToken ct = default)
    {
        var cacheKey = GetCacheKey(taxYear);
        if (memoryCache is not null && memoryCache.TryGetValue<TaxProfile>(cacheKey, out var cached) && cached is not null)
        {
            return cached;
        }

        var loaded = await context.ExecuteAsync(db =>
        {
            var col = db.GetCollection<TaxProfile>(LiteDbContext.TaxProfilesCollection);
            var existing = col.FindOne(Query.EQ(nameof(TaxProfile.TaxYear), taxYear));
            if (existing is not null) return existing;

            var fallback = new TaxProfile { Id = taxYear, TaxYear = taxYear };
            col.Upsert(fallback);
            return fallback;
        }, ct).ConfigureAwait(false);

        memoryCache?.Set(cacheKey, loaded, CacheDuration);
        return loaded;
    }

    public async Task UpsertProfileAsync(TaxProfile profile, CancellationToken ct = default)
    {
        var normalized = profile.Id <= 0 ? profile with { Id = profile.TaxYear } : profile;
        await context.ExecuteWriteAsync(db =>
        {
            var col = db.GetCollection<TaxProfile>(LiteDbContext.TaxProfilesCollection);
            col.Upsert(normalized);
        }, ct).ConfigureAwait(false);

        memoryCache?.Set(GetCacheKey(normalized.TaxYear), normalized, CacheDuration);
    }

    private static string GetCacheKey(int taxYear) => $"tax_profile:{taxYear}";
}
