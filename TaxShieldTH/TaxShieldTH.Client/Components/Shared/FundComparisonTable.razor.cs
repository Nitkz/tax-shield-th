using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class FundComparisonTable : ComponentBase
{
    [Parameter] public IReadOnlyList<FundRankedItemDto> Funds { get; set; } = [];
    [Parameter] public EventCallback<string> OnFundSelected { get; set; }

    protected Task InvokeSelectAsync(string fundCode) => OnFundSelected.InvokeAsync(fundCode);

    protected static Color GetFxChipColor(string policy) =>
        policy switch
        {
            "Hedged" => Color.Info,
            "Unhedged" => Color.Secondary,
            "Dynamic" => Color.Primary,
            _ => Color.Default
        };
}
