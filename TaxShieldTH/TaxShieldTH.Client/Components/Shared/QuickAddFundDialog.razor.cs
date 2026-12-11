using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Components.Shared;

public partial class QuickAddFundDialog : ComponentBase
{
    public sealed record QuickAddResult(string FundCode, bool OpenCsvImport);

    protected sealed record CategoryOption(
        string Value,
        string Title,
        string Subtitle,
        string Icon,
        double SuggestedTer,
        string DefaultFx);

    [CascadingParameter] private IMudDialogInstance MudDialog { get; set; } = default!;
    [Inject] private FundScreenerGrpc.FundScreenerGrpcClient ScreenerClient { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private string _fundCode = string.Empty;
    private string _secProjId = string.Empty;
    private string _fundNameTh = string.Empty;
    private string _amcName = string.Empty;
    private string _category = "ThaiESG_Bond";
    private double _terPct = 0.45;
    private double _masterFundTerPct;
    private string _fxPolicy = "None";
    private bool _isBusy;

    private bool IsThaiEsgCategory => _category.StartsWith("ThaiESG", StringComparison.OrdinalIgnoreCase);

    protected static readonly IReadOnlyList<CategoryOption> CategoryOptions =
    [
        new("ThaiESG_Bond", "Thai ESG ตราสารหนี้", "เสี่ยงต่ำ เน้นพักเงินลดหย่อน", Icons.Material.Filled.Shield, 0.45, "None"),
        new("ThaiESG_Equity", "Thai ESG หุ้นไทย", "เน้นเติบโตจากหุ้นยั่งยืนไทย", Icons.Material.Filled.TrendingUp, 0.80, "None"),
        new("RMF_US", "RMF หุ้นสหรัฐฯ", "ลงทุน S&P 500 / Nasdaq", Icons.Material.Filled.Public, 1.10, "Hedged"),
        new("RMF_Global", "RMF หุ้นโลก", "กระจายลงทุนทั่วโลก", Icons.Material.Filled.Language, 1.20, "Hedged")
    ];

    protected void SelectCategory(CategoryOption option)
    {
        _category = option.Value;
        _terPct = option.SuggestedTer;
        _fxPolicy = option.DefaultFx;
    }

    protected async Task SaveAsync(bool openCsvAfter)
    {
        if (string.IsNullOrWhiteSpace(_fundCode)) return;

        _isBusy = true;
        try
        {
            var effectiveFx = IsThaiEsgCategory ? "None" : (_fxPolicy == "None" ? "Hedged" : _fxPolicy);
            var saved = await ScreenerClient.UpsertFundAsync(new UpsertFundRequest
            {
                FundCode = _fundCode.Trim().ToUpperInvariant(),
                SecProjId = _secProjId?.Trim() ?? string.Empty,
                FundNameTh = _fundNameTh?.Trim() ?? string.Empty,
                AmcName = _amcName?.Trim() ?? string.Empty,
                Category = _category,
                TerPct = _terPct,
                MasterFundTerPct = _masterFundTerPct,
                FxPolicy = effectiveFx
            });

            Snackbar.Add($"เพิ่มกองทุน {saved.FundCode} เข้า Watchlist แล้ว", Severity.Success);
            MudDialog.Close(DialogResult.Ok(new QuickAddResult(saved.FundCode, openCsvAfter)));
        }
        catch (Exception ex)
        {
            Snackbar.Add($"บันทึกกองทุนไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected void Cancel() => MudDialog.Cancel();
}
