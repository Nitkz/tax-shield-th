using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using MudBlazor;

namespace TaxShieldTH.Client.Layout;

public partial class NavMenu : ComponentBase
{
    protected sealed record NavItem(string Title, string Href, string Icon, NavLinkMatch Match = NavLinkMatch.Prefix);

    protected IReadOnlyList<NavItem> Items { get; } =
    [
        new("Tax-Shield Simulator", "/", Icons.Material.Filled.Calculate, NavLinkMatch.All),
        new("Tax-Fund Explorer (ทั้งตลาด)", "/explorer", Icons.Material.Filled.TravelExplore),
        new("Compare Tax Funds (2–4 กอง)", "/compare", Icons.Material.Filled.CompareArrows),
        new("Fund Screener & Ranking", "/screener", Icons.Material.Filled.Leaderboard),
        new("December Execution Plan", "/execution", Icons.Material.Filled.CalendarMonth),
        new("Tax-Lot Vault", "/vault", Icons.Material.Filled.AccountBalanceWallet)
    ];

    protected IReadOnlyList<NavItem> SystemItems { get; } =
    [
        new("การตั้งค่า (Settings)", "/settings", Icons.Material.Filled.Settings)
    ];
}
