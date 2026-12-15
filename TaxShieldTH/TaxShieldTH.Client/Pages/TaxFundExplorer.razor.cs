using Grpc.Core;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Client.Services;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class TaxFundExplorer : ComponentBase, IDisposable
{
    private const int PageSize = 25;

    protected sealed record PolicyOption(string Value, string Label);

    protected static readonly IReadOnlyList<PolicyOption> PolicyOptions =
    [
        new("SovereignAndGovBond", "พันธบัตรรัฐ / ตราสารหนี้รัฐ"),
        new("CorporateAndFixedIncome", "ตราสารหนี้เอกชน / ตลาดเงิน"),
        new("ThaiEquityPassive", "หุ้นไทยดัชนี (SET50 / SETESG)"),
        new("ThaiEquityActive", "หุ้นไทยบริหารเชิงรุก"),
        new("UsEquity", "หุ้นสหรัฐฯ (S&P 500 / Nasdaq)"),
        new("GlobalEquity", "หุ้นโลก (Global / ACWI)"),
        new("TechAndThematic", "หุ้นเทค / AI / Healthcare"),
        new("RegionalAsiaEquity", "หุ้นเอเชีย / จีน / อินเดีย / เวียดนาม"),
        new("MixedAllocation", "กองทุนผสม (Balanced / Flex)"),
        new("GoldAndAlternative", "ทองคำ / REIT / อสังหาฯ")
    ];

    [Inject] private TaxFundAnalyzerGrpc.TaxFundAnalyzerGrpcClient AnalyzerClient { get; set; } = default!;
    [Inject] private CompareSelectionState SelectionState { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private TaxCatalogStatusResponse? _status;
    private List<TaxFundCatalogItemDto> _items = [];
    private string _keyword = string.Empty;
    private string _selectedTaxType = "ALL";
    private string _selectedAssetPolicy = "ALL";
    private string _selectedAmc = "ALL";
    private int _pageIndex;
    private int _totalCount;
    private bool _isLoading = true;
    private bool _isSyncingCatalog;
    private CatalogSyncProgressDto? _syncProgress;
    private string? _addingProjId;
    private string? _errorMessage;

    protected int TotalPages => Math.Max(1, (int)Math.Ceiling(_totalCount / (double)PageSize));

    protected bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(_keyword) ||
        _selectedTaxType != "ALL" ||
        _selectedAssetPolicy != "ALL" ||
        _selectedAmc != "ALL";

    protected override async Task OnInitializedAsync()
    {
        SelectionState.OnChanged += HandleSelectionChanged;
        await LoadStatusAsync();
        await LoadPageAsync();
    }

    private void HandleSelectionChanged() => InvokeAsync(StateHasChanged);

    private async Task LoadStatusAsync()
    {
        try
        {
            _status = await AnalyzerClient.GetTaxCatalogStatusAsync(new GetTaxCatalogStatusRequest());
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดสถานะทะเบียนกองทุนไม่สำเร็จ: {ex.Message}";
        }
    }

    protected async Task SyncCatalogAsync()
    {
        _isSyncingCatalog = true;
        _syncProgress = null;
        StateHasChanged();

        try
        {
            _syncProgress = await AnalyzerClient.StartCatalogSyncAsync(new SyncAllThaiTaxFundsRequest());
            StateHasChanged();

            while (_syncProgress is not null && !_syncProgress.IsCompleted)
            {
                await Task.Delay(400);
                _syncProgress = await AnalyzerClient.GetCatalogSyncProgressAsync(new GetTaxCatalogStatusRequest());
                StateHasChanged();
            }

            if (_syncProgress is not null)
            {
                Snackbar.Add(_syncProgress.Message, _syncProgress.Succeeded ? Severity.Success : Severity.Warning);
                if (_syncProgress.Succeeded)
                {
                    await LoadStatusAsync();
                    _pageIndex = 0;
                    await LoadPageAsync();
                }
            }
        }
        catch (Exception ex)
        {
            Snackbar.Add($"กวาดรายชื่อกองทุนไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSyncingCatalog = false;
            _syncProgress = null;
        }
    }

    protected async Task OnKeywordDebouncedAsync(string _)
    {
        await SearchFirstPageAsync();
    }

    protected async Task OnTaxTypeChangedAsync(string value)
    {
        _selectedTaxType = value;
        await SearchFirstPageAsync();
    }

    protected async Task OnAssetPolicyChangedAsync(string value)
    {
        _selectedAssetPolicy = value;
        await SearchFirstPageAsync();
    }

    protected async Task OnAmcChangedAsync(string value)
    {
        _selectedAmc = value;
        await SearchFirstPageAsync();
    }

    protected async Task SearchFirstPageAsync()
    {
        _pageIndex = 0;
        await LoadPageAsync();
    }

    protected async Task ResetFiltersAsync()
    {
        _keyword = string.Empty;
        _selectedTaxType = "ALL";
        _selectedAssetPolicy = "ALL";
        _selectedAmc = "ALL";
        _pageIndex = 0;
        await LoadPageAsync();
    }

    protected async Task OnPageChangedAsync(int oneBasedPage)
    {
        _pageIndex = Math.Max(0, oneBasedPage - 1);
        await LoadPageAsync();
    }

    protected async Task LoadPageAsync()
    {
        _isLoading = true;
        _errorMessage = null;
        try
        {
            var resp = await AnalyzerClient.SearchTaxFundCatalogAsync(new SearchTaxFundCatalogRequest
            {
                Keyword = _keyword?.Trim() ?? string.Empty,
                TaxType = _selectedTaxType == "ALL" ? string.Empty : _selectedTaxType,
                AssetPolicy = _selectedAssetPolicy == "ALL" ? string.Empty : _selectedAssetPolicy,
                AmcUniqueId = _selectedAmc == "ALL" ? string.Empty : _selectedAmc,
                Skip = _pageIndex * PageSize,
                Take = PageSize
            });

            _items = resp.Items.ToList();
            _totalCount = resp.TotalCount;
        }
        catch (Exception ex)
        {
            _errorMessage = $"ค้นหากองทุนไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected void ToggleCompare(TaxFundCatalogItemDto item)
    {
        var ok = SelectionState.Toggle(item.ProjId, item.FundCode, item.TaxType);
        if (!ok)
        {
            Snackbar.Add("เลือกเปรียบเทียบได้สูงสุด 4 กองทุน", Severity.Warning);
        }
    }

    protected async Task AddToScreenerAsync(TaxFundCatalogItemDto item)
    {
        _addingProjId = item.ProjId;
        try
        {
            var resp = await AnalyzerClient.AddFundToActiveScreenerAsync(new AddFundToActiveScreenerRequest
            {
                ProjIdOrCode = item.ProjId
            });

            Snackbar.Add(resp.Message, resp.Succeeded ? Severity.Success : Severity.Warning);
            if (resp.Succeeded)
            {
                await LoadPageAsync();
            }
        }
        catch (Exception ex)
        {
            Snackbar.Add($"เพิ่มกองทุนเข้า Screener ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _addingProjId = null;
        }
    }

    protected static string FormatPolicyLabel(string policy) =>
        PolicyOptions.FirstOrDefault(p => p.Value.Equals(policy, StringComparison.OrdinalIgnoreCase))?.Label ?? policy;

    public void Dispose()
    {
        SelectionState.OnChanged -= HandleSelectionChanged;
    }
}
