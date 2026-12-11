using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class Home : ComponentBase
{
    [Inject] private SimulatorGrpc.SimulatorGrpcClient SimulatorClient { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private TaxProfileDto? _profile;
    private SimulationResultDto? _simulation;
    private List<ChartSeries<double>> _chartSeries = [];
    private string[] _chartLabels = [];

    private double _budget = 167_098;
    private double _esgSharePct = 40;
    private double _expectedEsgReturnPct = 3.5;
    private double _expectedRmfReturnPct = 8.5;
    private bool _isInitialLoading = true;
    private bool _isSaving;
    private string? _errorMessage;

    protected string TaxSavedBreakdownText =>
        _simulation is null
            ? string.Empty
            : _simulation.OverflowBracketPortion > 0
                ? $"ฐาน 25%: {_simulation.TaxSavedBase:N0} บ. + ส่วนเกิน 20%: {_simulation.TaxSavedOverflow:N0} บ."
                : $"ล้างฐานภาษี 25% เต็มจำนวน ({_simulation.BaseBracketPortion:N0} บ.)";

    protected override async Task OnInitializedAsync()
    {
        await LoadInitialAsync();
    }

    protected async Task LoadInitialAsync()
    {
        _isInitialLoading = true;
        _errorMessage = null;
        try
        {
            var resp = await SimulatorClient.GetProfileAndSimulateAsync(new GetProfileRequest { TaxYear = 2569 });
            _profile = resp.Profile;
            _budget = resp.Profile.TargetBudget;
            _esgSharePct = resp.Profile.EsgSharePct;
            ApplySimulationResult(resp.Simulation);
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดข้อมูลจำลองภาษีผ่าน gRPC-Web ไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isInitialLoading = false;
        }
    }

    protected Task ResetToExactBracketCapAsync() => OnBudgetChangedAsync(166_098);

    protected async Task OnBudgetChangedAsync(double value)
    {
        _budget = value;
        await RecalculateAsync();
    }

    protected async Task OnEsgShareChangedAsync(double value)
    {
        _esgSharePct = value;
        await RecalculateAsync();
    }

    protected async Task OnEsgReturnChangedAsync(double value)
    {
        _expectedEsgReturnPct = value;
        await RecalculateAsync();
    }

    protected async Task OnRmfReturnChangedAsync(double value)
    {
        _expectedRmfReturnPct = value;
        await RecalculateAsync();
    }

    private async Task RecalculateAsync()
    {
        try
        {
            var sim = await SimulatorClient.RunSimulationAsync(new RunSimulationRequest
            {
                TaxYear = 2569,
                Budget = _budget,
                EsgSharePct = _esgSharePct,
                ExpectedEsgGrossReturnPct = _expectedEsgReturnPct,
                ExpectedRmfGrossReturnPct = _expectedRmfReturnPct,
                AvgEsgFeeDragPct = 0.50,
                AvgRmfFeeDragPct = 0.95
            });
            ApplySimulationResult(sim);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"คำนวณใหม่ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
    }

    protected async Task SaveAndStayAsync()
    {
        await SaveProfileCoreAsync();
    }

    protected async Task SaveAndGoToExecutionAsync()
    {
        if (await SaveProfileCoreAsync())
        {
            Navigation.NavigateTo("/execution");
        }
    }

    private async Task<bool> SaveProfileCoreAsync()
    {
        if (_profile is null) return false;
        _isSaving = true;
        try
        {
            _profile.TargetBudget = _budget;
            _profile.EsgSharePct = _esgSharePct;
            var saved = await SimulatorClient.SaveProfileAsync(new SaveProfileRequest { Profile = _profile });
            _profile = saved.Profile;
            ApplySimulationResult(saved.Simulation);
            Snackbar.Add($"บันทึกแผนงบประมาณ {_budget:N0} บาท (Thai ESG {_esgSharePct:0}%) เรียบร้อยแล้ว", Severity.Success);
            return true;
        }
        catch (Exception ex)
        {
            Snackbar.Add($"บันทึกไม่สำเร็จ: {ex.Message}", Severity.Error);
            return false;
        }
        finally
        {
            _isSaving = false;
        }
    }

    private void ApplySimulationResult(SimulationResultDto sim)
    {
        _simulation = sim;
        _chartLabels = sim.YearlyRows.Select(r => $"ปีที่ {r.Year}").ToArray();

        var portfolioValues = sim.YearlyRows.Select(r => Math.Round(r.TotalPortfolioValue, 0)).ToArray();
        var effectiveCostValues = sim.YearlyRows.Select(r => Math.Round(r.EffectiveCostBaseline, 0)).ToArray();

        _chartSeries =
        [
            new ChartSeries<double>
            {
                Name = "มูลค่าพอร์ตรวม (บาท)",
                Data = new ChartData<double>(portfolioValues)
            },
            new ChartSeries<double>
            {
                Name = "ต้นทุนจริงหลังหักภาษี (บาท)",
                Data = new ChartData<double>(effectiveCostValues)
            }
        ];
    }
}
