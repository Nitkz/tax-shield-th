using System.Globalization;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class RecordPurchaseDialog : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = default!;
    [Inject] private ExecutionVaultGrpc.ExecutionVaultGrpcClient ExecutionClient { get; set; } = default!;

    [Parameter] public string InitialFundCode { get; set; } = string.Empty;
    [Parameter] public IReadOnlyList<string> AvailableFunds { get; set; } = [];
    [Parameter] public string InitialDateIso { get; set; } = string.Empty;
    [Parameter] public double InitialAmountThb { get; set; } = 10_000;
    [Parameter] public int TrancheNo { get; set; }
    [Parameter] public bool LockFundCode { get; set; }

    private string _fundCode = string.Empty;
    private string _purchaseDateIso = string.Empty;
    private double _amountThb;
    private double? _navAtPurchase;
    private bool _isSaving;
    private string? _errorText;

    protected override void OnInitialized()
    {
        _fundCode = !string.IsNullOrWhiteSpace(InitialFundCode)
            ? InitialFundCode
            : (AvailableFunds.Count > 0 ? AvailableFunds[0] : string.Empty);

        _purchaseDateIso = !string.IsNullOrWhiteSpace(InitialDateIso)
            ? InitialDateIso
            : DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        _amountThb = InitialAmountThb > 0 ? Math.Round(InitialAmountThb, 2) : 10_000;
    }

    protected void Cancel() => MudDialog.Cancel();

    protected async Task SubmitAsync()
    {
        _errorText = null;
        if (string.IsNullOrWhiteSpace(_fundCode))
        {
            _errorText = "กรุณาเลือกรหัสกองทุน";
            return;
        }

        if (!DateOnly.TryParseExact(_purchaseDateIso.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            _errorText = "กรุณาระบุวันที่ในรูปแบบ YYYY-MM-DD (เช่น 2026-12-15)";
            return;
        }

        if (_amountThb <= 0)
        {
            _errorText = "ยอดเงินซื้อต้องมากกว่า 0 บาท";
            return;
        }

        _isSaving = true;
        try
        {
            var created = await ExecutionClient.RecordPurchaseAsync(new RecordPurchaseGrpcRequest
            {
                TaxYear = 2569,
                FundCode = _fundCode,
                PurchaseDateIso = _purchaseDateIso.Trim(),
                AmountThb = _amountThb,
                HasNavAtPurchase = _navAtPurchase is > 0,
                NavAtPurchase = _navAtPurchase ?? 0,
                TrancheNo = TrancheNo
            });

            MudDialog.Close(DialogResult.Ok(created));
        }
        catch (Exception ex)
        {
            _errorText = $"บันทึกไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isSaving = false;
        }
    }
}
