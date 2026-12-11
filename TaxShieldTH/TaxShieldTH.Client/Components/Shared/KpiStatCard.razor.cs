using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace TaxShieldTH.Client.Components.Shared;

public partial class KpiStatCard : ComponentBase
{
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;
    [Parameter] public string Value { get; set; } = "-";
    [Parameter] public string? Unit { get; set; }
    [Parameter] public string? HelperText { get; set; }
    [Parameter] public string? Icon { get; set; }
    [Parameter] public Color AccentColor { get; set; } = Color.Primary;
    [Parameter] public bool IsLoading { get; set; }
}
