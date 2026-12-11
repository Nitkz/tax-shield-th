using Microsoft.AspNetCore.Components;

namespace TaxShieldTH.Client.Components.Shared;

public partial class AsyncStateContainer : ComponentBase
{
    [Parameter] public bool IsLoading { get; set; }
    [Parameter] public string LoadingMessage { get; set; } = "กำลังโหลดข้อมูล...";
    [Parameter] public string? ErrorMessage { get; set; }
    [Parameter] public bool IsEmpty { get; set; }
    [Parameter] public string EmptyMessage { get; set; } = "ยังไม่มีข้อมูลแสดงผล";
    [Parameter] public EventCallback OnRetry { get; set; }
    [Parameter] public RenderFragment? EmptyContent { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }

    protected Task InvokeRetryAsync() => OnRetry.InvokeAsync();
}
