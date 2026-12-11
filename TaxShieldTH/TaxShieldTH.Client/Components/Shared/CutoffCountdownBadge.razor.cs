using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Client.Components.Shared;

public partial class CutoffCountdownBadge : ComponentBase
{
    [Parameter] public string LastOrderDateIso { get; set; } = "-";
    [Parameter] public string CutoffTimeIso { get; set; } = "15:30";
    [Parameter] public int RemainingBusinessDays { get; set; }
    [Parameter] public int AlertCode { get; set; }

    protected CutoffAlertLevel AlertEnum =>
        Enum.IsDefined(typeof(CutoffAlertLevel), AlertCode)
            ? (CutoffAlertLevel)AlertCode
            : CutoffAlertLevel.Normal;

    protected Color AlertColor => AlertEnum switch
    {
        CutoffAlertLevel.Normal => Color.Success,
        CutoffAlertLevel.Warning => Color.Warning,
        CutoffAlertLevel.Critical => Color.Error,
        CutoffAlertLevel.Expired => Color.Dark,
        _ => Color.Default
    };

    protected string DaysLeftText =>
        AlertEnum == CutoffAlertLevel.Expired
            ? "หมดเวลาปีภาษี"
            : $"เหลือ {RemainingBusinessDays} วันทำการ";
}
