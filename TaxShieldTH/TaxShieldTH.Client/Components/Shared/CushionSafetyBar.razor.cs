using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace TaxShieldTH.Client.Components.Shared;

public partial class CushionSafetyBar : ComponentBase
{
    [Parameter] public double MaxDrawdownPct { get; set; }
    [Parameter] public double TaxCushionPct { get; set; } = 25.0;

    protected double SafetyMargin => TaxCushionPct - MaxDrawdownPct;

    protected double RatioPct =>
        TaxCushionPct <= 0 ? 100.0 : Math.Clamp((MaxDrawdownPct / TaxCushionPct) * 100.0, 2.0, 100.0);

    protected Color BarColor =>
        SafetyMargin >= 10.0 ? Color.Success
        : SafetyMargin >= 0.0 ? Color.Warning
        : Color.Error;

    protected string MarginLabel =>
        SafetyMargin >= 10.0
            ? $"ความเสี่ยงต่ำ (ปลอดภัย)"
            : SafetyMargin >= 0.0
                ? $"ความเสี่ยงปานกลาง"
                : $"ความเสี่ยงสูง (เกินเกราะ)";

    protected string MarginCssClass =>
        SafetyMargin >= 10.0 ? "safety-bar__margin--safe"
        : SafetyMargin >= 0.0 ? "safety-bar__margin--warn"
        : "safety-bar__margin--danger";
}
