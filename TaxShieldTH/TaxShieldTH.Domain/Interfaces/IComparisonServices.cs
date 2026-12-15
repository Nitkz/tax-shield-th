using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Domain.Interfaces;

public interface ITaxFundComparisonService
{
    Task<TaxFundComparisonResult> CompareAsync(
        IReadOnlyList<string> fundCodes,
        ComparisonTimeframe timeframe = ComparisonTimeframe.Y1,
        DateOnly? asOfDate = null,
        CancellationToken ct = default);
}
