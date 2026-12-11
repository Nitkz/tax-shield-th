using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using TaxShieldTH.Client.Components.Shared;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class DecemberExecution : ComponentBase
{
    [Inject] private ExecutionVaultGrpc.ExecutionVaultGrpcClient ExecutionClient { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = default!;

    private DecemberPlanResponse? _plan;
    private int _trancheCount = 4;
    private bool _isLoading = true;
    private string? _errorMessage;

    protected double ExecutedProgressPct =>
        _plan is null || _plan.TotalTargetBudgetThb <= 0
            ? 0
            : Math.Clamp((_plan.TotalExecutedAmountThb / _plan.TotalTargetBudgetThb) * 100.0, 0.0, 100.0);

    protected override async Task OnInitializedAsync()
    {
        await LoadPlanAsync();
    }

    protected async Task LoadPlanAsync()
    {
        _isLoading = true;
        _errorMessage = null;
        try
        {
            _plan = await ExecutionClient.GetDecemberPlanAsync(new GetDecemberPlanRequest
            {
                TrancheCount = _trancheCount
            });
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดแผนการซื้อเดือนธันวาคมไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected async Task ChangeTrancheCountAsync(int count)
    {
        _trancheCount = count;
        await LoadPlanAsync();
    }

    protected async Task ConfirmTranchePurchaseAsync(TrancheItemDto tranche)
    {
        var parameters = new DialogParameters<RecordPurchaseDialog>
        {
            { x => x.InitialFundCode, tranche.FundCode },
            { x => x.AvailableFunds, new[] { tranche.FundCode } },
            { x => x.InitialDateIso, tranche.TargetDateIso },
            { x => x.InitialAmountThb, tranche.PlannedAmountThb },
            { x => x.TrancheNo, tranche.TrancheNo },
            { x => x.LockFundCode, true }
        };

        var options = new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<RecordPurchaseDialog>($"ยืนยันการซื้อจริง: {tranche.FundCode}", parameters, options);
        var res = await dialogRef.Result;

        if (res is { Canceled: false })
        {
            Snackbar.Add($"บันทึกรายการซื้อ {tranche.FundCode} เข้า Tax-Lot Vault และคำนวณงบคงเหลือใหม่แล้ว", Severity.Success);
            await LoadPlanAsync();
        }
    }

    protected async Task DownloadMarkdownAsync()
    {
        if (_plan is null) return;
        await JsRuntime.InvokeVoidAsync(
            "taxShieldDownloadText",
            $"TaxShieldTH-ExecutionPlan-{_plan.TaxYear}.md",
            "text/markdown",
            _plan.PlanMarkdown,
            false);
    }

    protected async Task DownloadCsvAsync()
    {
        if (_plan is null) return;
        await JsRuntime.InvokeVoidAsync(
            "taxShieldDownloadText",
            $"TaxShieldTH-ExecutionPlan-{_plan.TaxYear}.csv",
            "text/csv",
            _plan.PlanCsv,
            true);
    }
}
