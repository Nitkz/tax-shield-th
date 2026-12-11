using MudBlazor;

namespace TaxShieldTH.Client.Layout;

public static class TaxShieldTheme
{
    public static MudTheme Create() => new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#0f766e",
            Secondary = "#1d4ed8",
            Success = "#15803d",
            Warning = "#d97706",
            Error = "#dc2626",
            Info = "#0284c7",
            Background = "#f8fafc",
            Surface = "#ffffff",
            AppbarBackground = "#0f172a",
            AppbarText = "#f8fafc",
            DrawerBackground = "#ffffff"
        },
        PaletteDark = new PaletteDark
        {
            Primary = "#2dd4bf",
            Secondary = "#60a5fa",
            Success = "#4ade80",
            Warning = "#fbbf24",
            Error = "#f87171",
            Info = "#38bdf8",
            Background = "#0b1120",
            Surface = "#1e293b",
            AppbarBackground = "#0f172a",
            DrawerBackground = "#111827"
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = "10px"
        }
    };
}
