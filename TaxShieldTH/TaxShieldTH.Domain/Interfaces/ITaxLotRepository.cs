using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Domain.Interfaces;

public interface ITaxLotRepository
{
    Task<IReadOnlyList<TaxLot>> GetAllAsync(int? taxYear = null, CancellationToken ct = default);
    Task<IReadOnlyList<TaxLot>> GetByStatusAsync(TaxLotStatus status, int? taxYear = null, CancellationToken ct = default);
    Task<IReadOnlyList<TaxLot>> GetEligibleToSellOnOrBeforeAsync(DateOnly asOfDate, CancellationToken ct = default);
    Task<TaxLot?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task UpsertAsync(TaxLot taxLot, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);
}
