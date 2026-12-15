using Microsoft.AspNetCore.Components;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class CorrelationHeatmapGrid : ComponentBase
{
    [Parameter, EditorRequired] public IReadOnlyList<string> FundCodes { get; set; } = [];
    [Parameter, EditorRequired] public IReadOnlyList<PairwiseCorrelationEntryDto> Correlations { get; set; } = [];

    protected double GetCorrelation(string fundA, string fundB)
    {
        if (fundA.Equals(fundB, StringComparison.OrdinalIgnoreCase))
        {
            return 1.00;
        }

        var match = Correlations.FirstOrDefault(c =>
            (c.FundCodeA.Equals(fundA, StringComparison.OrdinalIgnoreCase) && c.FundCodeB.Equals(fundB, StringComparison.OrdinalIgnoreCase)) ||
            (c.FundCodeA.Equals(fundB, StringComparison.OrdinalIgnoreCase) && c.FundCodeB.Equals(fundA, StringComparison.OrdinalIgnoreCase)));

        return match?.Correlation ?? 0.0;
    }

    protected static string GetCorrelationClass(string fundA, string fundB, double corr)
    {
        if (fundA.Equals(fundB, StringComparison.OrdinalIgnoreCase)) return "corr-self";
        if (corr >= 0.90) return "corr-high";
        if (corr <= 0.35) return "corr-low";
        return "corr-mid";
    }
}
