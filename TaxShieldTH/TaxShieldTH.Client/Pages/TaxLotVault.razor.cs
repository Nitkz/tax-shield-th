using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using TaxShieldTH.Client.Components.Shared;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class TaxLotVault : ComponentBase
{
    [Inject] private ExecutionVaultGrpc.ExecutionVaultGrpcClient ExecutionClient { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = default!;

    private TaxVaultResponse? _vault;
    private bool _isLoading = true;
    private string? _errorMessage;

    protected override async Task OnInitializedAsync()
    {
        await LoadVaultAsync();
    }

    protected async Task LoadVaultAsync()
    {
        _isLoading = true;
        _errorMessage = null;
        try
        {
            _vault = await ExecutionClient.GetTaxVaultAsync(new GetTaxVaultRequest { TaxYear = 2569 });
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดข้อมูลทะเบียน Tax-Lot ไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected async Task OpenManualPurchaseDialogAsync()
    {
        if (_vault is null) return;

        var parameters = new DialogParameters<RecordPurchaseDialog>
        {
            { x => x.AvailableFunds, _vault.AvailableFundCodes.ToList() },
            { x => x.InitialAmountThb, 20_000 },
            { x => x.LockFundCode, false }
        };

        var options = new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<RecordPurchaseDialog>("บันทึกรายการซื้อกองทุนลดหย่อนภาษี", parameters, options);
        var res = await dialogRef.Result;
        if (res is { Canceled: false })
        {
            await LoadVaultAsync();
        }
    }

    protected async Task OpenUpdateNavDialogAsync(TaxLotDto lot)
    {
        var parameters = new DialogParameters<UpdateLotNavDialog>
        {
            { x => x.LotId, lot.Id },
            { x => x.FundCode, lot.FundCode },
            { x => x.AmountThb, lot.AmountThb },
            { x => x.InitialNav, lot.NavAtPurchase }
        };

        var options = new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<UpdateLotNavDialog>("อัปเดตราคา NAV จัดสรรจริง", parameters, options);
        var res = await dialogRef.Result;
        if (res is { Canceled: false })
        {
            await LoadVaultAsync();
        }
    }

    protected async Task DeleteLotAsync(TaxLotDto lot)
    {
        var confirmed = await DialogService.ShowMessageBoxAsync(
            "ยืนยันการลบรายการ",
            $"ต้องการลบรายการซื้อ {lot.FundCode} วันที่ {lot.PurchaseDateIso} ({lot.AmountThb:N2} บาท) หรือไม่?",
            yesText: "ลบรายการ",
            cancelText: "ยกเลิก");

        if (confirmed != true) return;

        try
        {
            await ExecutionClient.DeleteTaxLotAsync(new DeleteTaxLotRequest { LotId = lot.Id });
            Snackbar.Add($"ลบรายการ {lot.FundCode} เรียบร้อยแล้ว", Severity.Info);
            await LoadVaultAsync();
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ลบไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
    }

    protected async Task DownloadLotsCsvAsync()
    {
        if (_vault is null) return;
        await JsRuntime.InvokeVoidAsync(
            "taxShieldDownloadText",
            $"TaxShieldTH-TaxLots-{_vault.TaxYear}.csv",
            "text/csv",
            _vault.LotsCsv,
            true);
    }
}
