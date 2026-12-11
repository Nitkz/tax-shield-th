using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.Domain.Interfaces;

public interface IFundScoreRepository
{
    Task<IReadOnlyList<FundScore>> GetAllAsync(CancellationToken ct = default);
    Task<FundScore?> GetByFundCodeAsync(string fundCode, CancellationToken ct = default);
    Task UpsertManyAsync(IEnumerable<FundScore> scores, CancellationToken ct = default);
    Task DeleteByFundCodeAsync(string fundCode, CancellationToken ct = default);
}
