using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace TaxShieldTH.Client.Components.Shared;

public partial class PageSectionHeader : ComponentBase
{
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;
    [Parameter] public string? Subtitle { get; set; }
    [Parameter] public string? Icon { get; set; }
    [Parameter] public Color IconColor { get; set; } = Color.Primary;
    [Parameter] public RenderFragment? Actions { get; set; }
}
