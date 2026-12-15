using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Client.Components.Shared;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class FundScreener : ComponentBase
{
    [Inject] private FundScreenerGrpc.FundScreenerGrpcClient ScreenerClient { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;

    private FxMacroSignalDto? _fxSignal;
    private List<FundRankedItemDto> _allFunds = [];
    private bool _isLoading = true;
    private string? _errorMessage;

    protected IReadOnlyList<FundRankedItemDto> ThaiEsgFunds =>
        _allFunds.Where(f => f.IsThaiEsg).ToList();

    protected IReadOnlyList<FundRankedItemDto> ForeignRmfFunds =>
        _allFunds.Where(f => !f.IsThaiEsg).ToList();

    protected override async Task OnInitializedAsync()
    {
        await LoadScreenerAsync();
    }

    protected async Task LoadScreenerAsync()
    {
        _isLoading = true;
        _errorMessage = null;
        try
        {
            var resp = await ScreenerClient.GetScreenerSnapshotAsync(new GetScreenerRequest());
            _fxSignal = resp.FxSignal;
            _allFunds = resp.Funds.ToList();
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดตารางจัดอันดับกองทุนไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected async Task OpenFundDetailDialogAsync(string fundCode)
    {
        var parameters = new DialogParameters<FundDetailDialog>
        {
            { x => x.FundCode, fundCode }
        };
        var options = new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseButton = true };

        var dialogRef = await DialogService.ShowAsync<FundDetailDialog>($"วิเคราะห์เชิงลึก: {fundCode}", parameters, options);
        var result = await dialogRef.Result;
        if (result is { Canceled: false })
        {
            await LoadScreenerAsync();
        }
    }

    protected async Task OpenQuickAddDialogAsync()
    {
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<QuickAddFundDialog>("เพิ่มกองทุนที่สนใจ", options);
        var result = await dialogRef.Result;
        if (result is { Canceled: false, Data: QuickAddFundDialog.QuickAddResult added })
        {
            if (added.OpenCsvImport)
            {
                var importParams = new DialogParameters<DataSyncImportDialog>
                {
                    { x => x.InitialFundCode, added.FundCode }
                };
                var importRef = await DialogService.ShowAsync<DataSyncImportDialog>("นำเข้าข้อมูล NAV & ตั้งค่าผู้เสียภาษี", importParams, options);
                await importRef.Result;
            }

            await LoadScreenerAsync();
        }
        else if (result is { Canceled: false })
        {
            await LoadScreenerAsync();
        }
    }

    protected async Task OpenCsvImportDialogAsync()
    {
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<DataSyncImportDialog>("นำเข้าข้อมูล NAV (CSV)", options);
        var result = await dialogRef.Result;
        if (result is { Canceled: false })
        {
            await LoadScreenerAsync();
        }
    }
}
