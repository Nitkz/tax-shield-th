using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Client.Services;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class TaxFundComparator : ComponentBase
{
    protected sealed record TimeframeOption(string Value, string Label);

    protected static readonly IReadOnlyList<TimeframeOption> TimeframeOptions =
    [
        new("M3", "3M"),
        new("M6", "6M"),
        new("Y1", "1Y"),
        new("Y3", "3Y"),
        new("MaxCommon", "Max")
    ];

    [Inject] private TaxFundAnalyzerGrpc.TaxFundAnalyzerGrpcClient AnalyzerClient { get; set; } = default!;
    [Inject] private CompareSelectionState SelectionState { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private string _timeframe = "Y1";
    private bool _isLoading;
    private string? _errorMessage;
    private string? _sendingFundCode;
    private CompareSyncProgressDto? _compareProgress;
    private CompareTaxFundsResponse? _result;
    private List<ChartSeries<double>> _chartSeries = [];
    private string[] _chartLabels = [];

    protected double CompareProgressPct =>
        _compareProgress is { TotalSteps: > 0 }
            ? Math.Clamp((_compareProgress.CurrentStep * 100.0) / _compareProgress.TotalSteps, 0.0, 100.0)
            : 0.0;

    protected override async Task OnInitializedAsync()
    {
        if (SelectionState.Selected.Count >= 2)
        {
            await LoadComparisonAsync();
        }
    }

    protected async Task ChangeTimeframeAsync(string timeframe)
    {
        _timeframe = timeframe;
        if (SelectionState.Selected.Count >= 2)
        {
            await LoadComparisonAsync();
        }
    }

    protected async Task RemoveFundAsync(string projIdOrCode)
    {
        SelectionState.Remove(projIdOrCode);
        if (SelectionState.Selected.Count >= 2)
        {
            await LoadComparisonAsync();
        }
        else
        {
            _result = null;
            _chartSeries = [];
            _chartLabels = [];
        }
    }

    protected async Task LoadComparisonAsync()
    {
        if (SelectionState.Selected.Count < 2) return;

        _isLoading = true;
        _errorMessage = null;
        _compareProgress = null;
        StateHasChanged();

        try
        {
            var req = new CompareTaxFundsRequest { Timeframe = _timeframe };
            req.FundCodesOrProjIds.AddRange(SelectionState.Selected.Select(x => x.ProjIdOrCode));

            _compareProgress = await AnalyzerClient.StartCompareTaxFundsAsync(req);
            StateHasChanged();

            while (_compareProgress is not null && !_compareProgress.IsCompleted)
            {
                await Task.Delay(350);
                _compareProgress = await AnalyzerClient.GetCompareTaxFundsProgressAsync(new GetCompareProgressRequest
                {
                    JobId = _compareProgress.JobId
                });
                StateHasChanged();
            }

            if (_compareProgress is { Succeeded: false })
            {
                _errorMessage = _compareProgress.Message;
                _result = null;
            }
            else if (_compareProgress?.Result is not null)
            {
                _result = _compareProgress.Result;
                BuildChartData(_result);
            }
        }
        catch (Exception ex)
        {
            _errorMessage = $"คำนวณเปรียบเทียบกองทุนไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
            _compareProgress = null;
        }
    }

    private void BuildChartData(CompareTaxFundsResponse resp)
    {
        var nonEmpty = resp.NormalizedSeries.Where(s => s.Points.Count > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            _chartSeries = [];
            _chartLabels = [];
            return;
        }

        // Downsample to at most 40 points so MudChart renders crisply
        var totalPoints = nonEmpty[0].Points.Count;
        var step = Math.Max(1, totalPoints / 40);
        var indices = new List<int>();
        for (int i = 0; i < totalPoints; i += step)
        {
            indices.Add(i);
        }
        if (indices[^1] != totalPoints - 1)
        {
            indices.Add(totalPoints - 1);
        }

        _chartLabels = indices
            .Select((idx, pos) => pos % 5 == 0 || pos == indices.Count - 1
                ? nonEmpty[0].Points[idx].DateIso[5..]
                : string.Empty)
            .ToArray();

        var seriesList = new List<ChartSeries<double>>();
        foreach (var s in nonEmpty)
        {
            var data = indices.Select(idx => idx < s.Points.Count ? s.Points[idx].NormalizedIndex : 100.0).ToArray();
            seriesList.Add(new ChartSeries<double>
            {
                Name = s.FundCode,
                Data = new ChartData<double>(data)
            });
        }

        // Tax-Shield Break-Even Floor reference line
        var floorData = Enumerable.Repeat(resp.TaxBreakEvenFloorIndex, indices.Count).ToArray();
        seriesList.Add(new ChartSeries<double>
        {
            Name = $"คุ้มทุนหลังหักภาษี ({resp.TaxBreakEvenFloorIndex:0.0})",
            Data = new ChartData<double>(floorData)
        });

        _chartSeries = seriesList;
    }

    protected string? GetWinner(string metricKey) =>
        _result is not null && _result.WinnerByMetric.TryGetValue(metricKey, out var code)
            ? code
            : null;

    protected IReadOnlyList<string> FundCodesList =>
        _result?.FundRows.Select(r => r.FundCode).ToList() ?? [];

    protected IReadOnlyList<MetricCellValue> BuildCells(Func<TaxFundComparisonRowDto, string> formatter) =>
        _result is null
            ? []
            : _result.FundRows.Select(r => new MetricCellValue(r.FundCode, formatter(r))).ToList();

    protected async Task SendWinnerToExecutionAsync(string fundCode)
    {
        _sendingFundCode = fundCode;
        try
        {
            var resp = await AnalyzerClient.AddFundToActiveScreenerAsync(new AddFundToActiveScreenerRequest
            {
                ProjIdOrCode = fundCode
            });
            Snackbar.Add(resp.Message, resp.Succeeded ? Severity.Success : Severity.Warning);
            if (resp.Succeeded)
            {
                Navigation.NavigateTo("/execution");
            }
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ส่งเข้าแผนซื้อไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _sendingFundCode = null;
        }
    }
}
