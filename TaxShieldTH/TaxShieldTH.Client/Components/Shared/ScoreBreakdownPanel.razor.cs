using Microsoft.AspNetCore.Components;

namespace TaxShieldTH.Client.Components.Shared;

public partial class ScoreBreakdownPanel : ComponentBase
{
    [Parameter] public bool IsThaiEsg { get; set; }
    [Parameter] public double FeeScore { get; set; }
    [Parameter] public double SafetyOrEfficiencyScore { get; set; }
    [Parameter] public double RiskOrFxBonusScore { get; set; }
    [Parameter] public string? RationaleSummary { get; set; }

    protected double Pillar1Max => IsThaiEsg ? 30.0 : 35.0;
    protected double Pillar2Max => 40.0;
    protected double Pillar3Max => IsThaiEsg ? 30.0 : 25.0;

    protected string Pillar1Label => IsThaiEsg
        ? "1. ค่าธรรมเนียมต่ำ (Low TER)"
        : "1. ต้นทุนค่าธรรมเนียมรวม (Thai + Master TER)";

    protected string Pillar2Label => IsThaiEsg
        ? "2. ความปลอดภัย Drawdown เทียบเกราะภาษี 25%"
        : "2. ประสิทธิภาพผลตอบแทนเทียบความเสี่ยง (Sharpe 3Y)";

    protected string Pillar3Label => IsThaiEsg
        ? "3. ผลตอบแทนปรับความเสี่ยง (Sharpe Ratio 3Y)"
        : "3. โบนัสความสอดคล้องทิศทางค่าเงิน (FX Signal Bonus)";

    protected static double ToPct(double val, double max) =>
        max <= 0 ? 0 : Math.Clamp((val / max) * 100.0, 0.0, 100.0);
}
