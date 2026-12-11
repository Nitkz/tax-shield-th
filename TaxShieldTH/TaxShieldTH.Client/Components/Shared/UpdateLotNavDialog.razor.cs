using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class UpdateLotNavDialog : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = default!;
    [Inject] private ExecutionVaultGrpc.ExecutionVaultGrpcClient ExecutionClient { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    [Parameter, EditorRequired] public string LotId { get; set; } = string.Empty;
    [Parameter] public string FundCode { get; set; } = string.Empty;
    [Parameter] public double AmountThb { get; set; }
    [Parameter] public double InitialNav { get; set; }

    private double _navValue;
    private bool _isSaving;

    protected override void OnInitialized()
    {
        _navValue = InitialNav > 0 ? InitialNav : 10.0000;
    }

    protected void Cancel() => MudDialog.Cancel();

    protected async Task SaveAsync()
    {
        _isSaving = true;
        try
        {
            var updated = await ExecutionClient.UpdateTaxLotNavAsync(new UpdateTaxLotNavRequest
            {
                LotId = LotId,
                NavAtPurchase = _navValue
            });
            Snackbar.Add($"อัปเดตจำนวนหน่วยลงทุนเป็น {updated.Units:N4} หน่วยแล้ว", Severity.Success);
            MudDialog.Close(DialogResult.Ok(updated));
        }
        catch (Exception ex)
        {
            Snackbar.Add($"อัปเดตไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSaving = false;
        }
    }
}
