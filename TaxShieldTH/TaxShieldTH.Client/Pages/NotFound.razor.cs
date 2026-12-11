using Microsoft.AspNetCore.Components;

namespace TaxShieldTH.Client.Pages;

public partial class NotFound : ComponentBase
{
    [Inject] private NavigationManager Navigation { get; set; } = default!;

    protected void NavigateHome() => Navigation.NavigateTo("/");
}
