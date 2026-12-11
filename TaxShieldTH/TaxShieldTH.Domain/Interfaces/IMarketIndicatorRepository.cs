using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.Domain.Interfaces;

public interface IMarketIndicatorRepository
{
    Task<IReadOnlyList<MarketIndicator>> GetRangeAsync(
        string symbol,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        CancellationToken ct = default);

    Task<MarketIndicator?> GetLatestAsync(string symbol, CancellationToken ct = default);
    Task<DateOnly?> GetLatestDateAsync(string symbol, CancellationToken ct = default);
    Task<int> CountBySymbolAsync(string symbol, CancellationToken ct = default);
    Task<int> UpsertBulkAsync(IEnumerable<MarketIndicator> indicators, CancellationToken ct = default);
}
