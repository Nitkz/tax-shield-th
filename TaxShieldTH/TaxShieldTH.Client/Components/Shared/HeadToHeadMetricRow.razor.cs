using Microsoft.AspNetCore.Components;
using TaxShieldTH.Client.Services;

namespace TaxShieldTH.Client.Components.Shared;

public partial class HeadToHeadMetricRow : ComponentBase
{
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;
    [Parameter] public string? Hint { get; set; }
    [Parameter] public string? WinnerFundCode { get; set; }
    [Parameter, EditorRequired] public IReadOnlyList<MetricCellValue> Cells { get; set; } = [];
}
