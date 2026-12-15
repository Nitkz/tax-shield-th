using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class FundDetailDialog : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = default!;
    [Inject] private FundScreenerGrpc.FundScreenerGrpcClient ScreenerClient { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    [Parameter, EditorRequired] public string FundCode { get; set; } = string.Empty;

    private FundDetailResponse? _detail;
    private FundRankedItemDto? _fund;
    private List<ChartSeries<double>> _navSeries = [];
    private string[] _navLabels = [];
    private double _editMasterTerPct;
    private string _editCutoffDateIso = string.Empty;
    private string _editCutoffTimeIso = string.Empty;
    private bool _isLoading = true;
    private bool _isSaving;
    private string? _errorMessage;

    protected override async Task OnInitializedAsync()
    {
        await LoadDetailAsync();
    }

    protected async Task LoadDetailAsync()
    {
        _isLoading = true;
        _errorMessage = null;
        try
        {
            var resp = await ScreenerClient.GetFundDetailAsync(new GetFundDetailRequest { FundCode = FundCode });
            _detail = resp;
            _fund = resp.Fund;
            _editMasterTerPct = _fund.MasterFundTerPct;
            _editCutoffDateIso = _fund.LastTaxOrderDateOverrideIso;
            _editCutoffTimeIso = _fund.CutoffTimeOverrideIso;

            if (resp.SampledNavHistory.Count > 1)
            {
                var values = resp.SampledNavHistory.Select(p => Math.Round(p.Nav, 4)).ToArray();
                _navLabels = resp.SampledNavHistory
                    .Select((p, idx) => idx % 6 == 0 || idx == resp.SampledNavHistory.Count - 1 ? p.DateIso[..7] : string.Empty)
                    .ToArray();

                _navSeries =
                [
                    new ChartSeries<double>
                    {
                        Name = $"{_fund.FundCode} NAV",
                        Data = new ChartData<double>(values)
                    }
                ];
            }
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดข้อมูลกองทุนไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected async Task SaveOverridesAsync()
    {
        if (_fund is null) return;
        _isSaving = true;
        try
        {
            var updated = await ScreenerClient.UpdateFundOverridesAsync(new UpdateFundOverridesRequest
            {
                FundCode = _fund.FundCode,
                MasterFundTerPct = _editMasterTerPct,
                LastTaxOrderDateOverrideIso = _editCutoffDateIso?.Trim() ?? string.Empty,
                CutoffTimeOverrideIso = _editCutoffTimeIso?.Trim() ?? string.Empty
            });

            Snackbar.Add($"บันทึกค่าตั้งต้นของ {_fund.FundCode} และคำนวณคะแนนใหม่แล้ว", Severity.Success);
            MudDialog.Close(DialogResult.Ok(updated));
        }
        catch (Exception ex)
        {
            Snackbar.Add($"บันทึกไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSaving = false;
        }
    }

    protected async Task DeleteFundAsync()
    {
        if (_fund is null) return;
        _isSaving = true;
        try
        {
            await ScreenerClient.DeleteFundAsync(new DeleteFundRequest { FundCode = _fund.FundCode });
            Snackbar.Add($"ลบกองทุน {_fund.FundCode} ออกจากรายการแล้ว", Severity.Info);
            MudDialog.Close(DialogResult.Ok(true));
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ลบกองทุนไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSaving = false;
        }
    }

    protected void Close() => MudDialog.Cancel();
}
