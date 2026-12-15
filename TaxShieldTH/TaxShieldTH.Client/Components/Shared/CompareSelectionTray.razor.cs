using Microsoft.AspNetCore.Components;
using TaxShieldTH.Client.Services;

namespace TaxShieldTH.Client.Components.Shared;

public partial class CompareSelectionTray : ComponentBase, IDisposable
{
    [Inject] private CompareSelectionState SelectionState { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    protected override void OnInitialized()
    {
        SelectionState.OnChanged += HandleStateChanged;
    }

    private void HandleStateChanged() => InvokeAsync(StateHasChanged);

    protected void NavigateToCompare() => Navigation.NavigateTo("/compare");

    public void Dispose()
    {
        SelectionState.OnChanged -= HandleStateChanged;
    }
}
