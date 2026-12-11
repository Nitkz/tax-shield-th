using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class MarketRadarCard : ComponentBase
{
    [Parameter, EditorRequired] public MarketRadarItemDto Item { get; set; } = default!;

    protected bool IsUsdThb => Item.Symbol.Equals("USDTHB", StringComparison.OrdinalIgnoreCase);

    protected bool IsDip => !IsUsdThb && Item.HasData && ((Item.Sma20 > 0 && Item.Close < Item.Sma20) || Item.Rsi14 < 40.0);

    protected string BadgeText
    {
        get
        {
            if (!Item.HasData) return "N/A";
            if (IsUsdThb)
            {
                if (Item.Sma200 <= 0) return "FX";
                var dev = ((Item.Close - Item.Sma200) / Item.Sma200) * 100.0;
                return dev > 1.5 ? "บาทอ่อน (Hedged)" : dev < -1.5 ? "บาทแข็ง (Unhedged)" : "FX สมดุล";
            }
            return IsDip ? "DIP ZONE" : Item.Rsi14 > 70 ? "OVERBOUGHT" : "NORMAL";
        }
    }

    protected Color BadgeColor
    {
        get
        {
            if (!Item.HasData) return Color.Default;
            if (IsUsdThb) return Color.Secondary;
            return IsDip ? Color.Success : Item.Rsi14 > 70 ? Color.Warning : Color.Info;
        }
    }
}
