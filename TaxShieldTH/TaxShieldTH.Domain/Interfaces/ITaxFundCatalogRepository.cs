using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Interfaces;

public interface ITaxFundCatalogRepository
{
    Task<IReadOnlyList<TaxFundCatalogItem>> GetAllAsync(CancellationToken ct = default);
    Task<TaxFundCatalogItem?> GetByProjIdAsync(string projId, CancellationToken ct = default);
    Task<TaxFundCatalogItem?> GetByFundCodeAsync(string fundCode, CancellationToken ct = default);

    Task<(IReadOnlyList<TaxFundCatalogItem> Items, int TotalCount)> SearchAsync(
        string? keyword = null,
        TaxFundType? taxType = null,
        TaxFundAssetPolicy? assetPolicy = null,
        string? amcUniqueId = null,
        int skip = 0,
        int take = 50,
        CancellationToken ct = default);

    Task<IReadOnlyList<(string AmcUniqueId, string AmcNameTh)>> GetAmcsAsync(CancellationToken ct = default);
    Task<int> CountAsync(CancellationToken ct = default);
    Task UpsertAsync(TaxFundCatalogItem item, CancellationToken ct = default);
    Task UpsertManyAsync(IEnumerable<TaxFundCatalogItem> items, CancellationToken ct = default);
}
