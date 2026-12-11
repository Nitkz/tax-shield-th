using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.Client.Components.Shared;

public partial class StatusSignalChip : ComponentBase
{
    [Parameter] public DipActionSignal? DipSignal { get; set; }
    [Parameter] public CutoffAlertLevel? CutoffAlert { get; set; }
    [Parameter] public string? Label { get; set; }
    [Parameter] public Color Color { get; set; } = Color.Default;
    [Parameter] public string? Icon { get; set; }
    [Parameter] public Size Size { get; set; } = Size.Small;
    [Parameter] public Variant Variant { get; set; } = Variant.Filled;

    protected string ResolvedText =>
        !string.IsNullOrWhiteSpace(Label) ? Label
        : DipSignal.HasValue ? DipSignal.Value switch
        {
            DipActionSignal.BuyDip => "BUY DIP",
            DipActionSignal.Scheduled => "SCHEDULED",
            DipActionSignal.Wait => "WAIT",
            DipActionSignal.MandatoryDeadlineOverride => "MANDATORY OVERRIDE",
            _ => DipSignal.Value.ToString()
        }
        : CutoffAlert.HasValue ? CutoffAlert.Value switch
        {
            CutoffAlertLevel.Normal => "ปกติ",
            CutoffAlertLevel.Warning => "ใกล้ Cutoff",
            CutoffAlertLevel.Critical => "ด่วนมาก",
            CutoffAlertLevel.Expired => "หมดเวลา",
            _ => CutoffAlert.Value.ToString()
        }
        : "-";

    protected Color ResolvedColor =>
        DipSignal.HasValue ? DipSignal.Value switch
        {
            DipActionSignal.BuyDip => Color.Success,
            DipActionSignal.Scheduled => Color.Info,
            DipActionSignal.Wait => Color.Warning,
            DipActionSignal.MandatoryDeadlineOverride => Color.Error,
            _ => Color
        }
        : CutoffAlert.HasValue ? CutoffAlert.Value switch
        {
            CutoffAlertLevel.Normal => Color.Success,
            CutoffAlertLevel.Warning => Color.Warning,
            CutoffAlertLevel.Critical => Color.Error,
            CutoffAlertLevel.Expired => Color.Dark,
            _ => Color
        }
        : Color;

    protected string? ResolvedIcon =>
        !string.IsNullOrWhiteSpace(Icon) ? Icon
        : DipSignal.HasValue ? DipSignal.Value switch
        {
            DipActionSignal.BuyDip => Icons.Material.Filled.TrendingDown,
            DipActionSignal.Scheduled => Icons.Material.Filled.EventAvailable,
            DipActionSignal.Wait => Icons.Material.Filled.HourglassEmpty,
            DipActionSignal.MandatoryDeadlineOverride => Icons.Material.Filled.PriorityHigh,
            _ => null
        }
        : null;
}
