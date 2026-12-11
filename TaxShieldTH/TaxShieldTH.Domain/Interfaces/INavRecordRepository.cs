using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.Domain.Interfaces;

public interface INavRecordRepository
{
    Task<IReadOnlyList<NavRecord>> GetRangeAsync(
        string fundCode,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        CancellationToken ct = default);

    Task<DateOnly?> GetLatestDateAsync(string fundCode, CancellationToken ct = default);
    Task<NavRecord?> GetLatestAsync(string fundCode, CancellationToken ct = default);
    Task<int> CountByFundAsync(string fundCode, CancellationToken ct = default);
    Task<int> UpsertBulkAsync(IEnumerable<NavRecord> records, CancellationToken ct = default);
}
