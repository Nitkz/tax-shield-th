using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.Domain.Interfaces;

public interface ITaxProfileRepository
{
    Task<TaxProfile> GetActiveProfileAsync(int taxYear = 2569, CancellationToken ct = default);
    Task UpsertProfileAsync(TaxProfile profile, CancellationToken ct = default);
}
