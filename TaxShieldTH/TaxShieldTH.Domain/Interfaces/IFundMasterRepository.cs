using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Interfaces;

public interface IFundMasterRepository
{
    Task<IReadOnlyList<FundMaster>> GetAllAsync(CancellationToken ct = default);
    Task<FundMaster?> GetByCodeAsync(string fundCode, CancellationToken ct = default);
    Task<IReadOnlyList<FundMaster>> GetByCategoryAsync(FundCategory category, CancellationToken ct = default);
    Task UpsertAsync(FundMaster fund, CancellationToken ct = default);
    Task UpsertManyAsync(IEnumerable<FundMaster> funds, CancellationToken ct = default);
    Task<bool> DeleteAsync(string fundCode, CancellationToken ct = default);
    Task<int> CountAsync(CancellationToken ct = default);
}
