using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Client.Components.Shared;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Pages;

public partial class Settings : ComponentBase
{
    [Inject] private SimulatorGrpc.SimulatorGrpcClient SimulatorClient { get; set; } = default!;
    [Inject] private DataSyncGrpc.DataSyncGrpcClient DataSyncClient { get; set; } = default!;
    [Inject] private SystemStatusGrpc.SystemStatusGrpcClient StatusClient { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private TaxProfileDto? _profile;
    private ApiKeyStatusResponse? _apiStatus;
    private List<ApiKeyTestResultDto> _testResults = [];
    private int _fundCount;
    private string _secFactsheetKey = string.Empty;
    private string _secDailyInfoKey = string.Empty;
    private string _botApiKey = string.Empty;
    private bool _isLoading = true;
    private bool _isBusy;
    private string? _errorMessage;

    protected override async Task OnInitializedAsync()
    {
        await LoadSettingsAsync();
    }

    protected async Task LoadSettingsAsync()
    {
        _isLoading = true;
        _errorMessage = null;
        try
        {
            var profileResp = await SimulatorClient.GetProfileAndSimulateAsync(new GetProfileRequest { TaxYear = 2569 });
            _profile = profileResp.Profile;
            _apiStatus = await DataSyncClient.GetApiKeyStatusAsync(new GetApiKeyStatusRequest());
            var status = await StatusClient.GetStatusAsync(new GetStatusRequest());
            _fundCount = status.SeededFundCount;
        }
        catch (Exception ex)
        {
            _errorMessage = $"โหลดการตั้งค่าไม่สำเร็จ: {ex.Message}";
        }
        finally
        {
            _isLoading = false;
        }
    }

    protected async Task SaveProfileAsync()
    {
        if (_profile is null) return;
        _isBusy = true;
        try
        {
            await SimulatorClient.SaveProfileAsync(new SaveProfileRequest { Profile = _profile });
            Snackbar.Add("บันทึกข้อมูลผู้เสียภาษีเรียบร้อยแล้ว", Severity.Success);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"บันทึกโปรไฟล์ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected async Task SaveApiKeysAsync()
    {
        _isBusy = true;
        try
        {
            _apiStatus = await DataSyncClient.SaveApiKeysAsync(new SaveApiKeysRequest
            {
                SecFactsheetKey = _secFactsheetKey?.Trim() ?? string.Empty,
                SecDailyInfoKey = _secDailyInfoKey?.Trim() ?? string.Empty,
                BotApiKey = _botApiKey?.Trim() ?? string.Empty
            });

            _secFactsheetKey = string.Empty;
            _secDailyInfoKey = string.Empty;
            _botApiKey = string.Empty;
            Snackbar.Add($"บันทึก API Key ลง appsettings.Local.json แล้ว ({_apiStatus.ActiveMode})", Severity.Success);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"บันทึก API Key ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected async Task ClearApiKeysAsync()
    {
        _isBusy = true;
        try
        {
            _apiStatus = await DataSyncClient.SaveApiKeysAsync(new SaveApiKeysRequest { ClearAll = true });
            _testResults.Clear();
            Snackbar.Add("ล้าง API Key ทั้งหมดแล้ว", Severity.Info);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ล้าง API Key ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected async Task TestApiKeysAsync()
    {
        _isBusy = true;
        try
        {
            var resp = await DataSyncClient.TestApiKeysAsync(new TestApiKeysRequest
            {
                SecFactsheetKey = _secFactsheetKey?.Trim() ?? string.Empty,
                SecDailyInfoKey = _secDailyInfoKey?.Trim() ?? string.Empty,
                BotApiKey = _botApiKey?.Trim() ?? string.Empty
            });

            _testResults = resp.Results.ToList();
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ทดสอบ Key ไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isBusy = false;
        }
    }

    protected async Task OpenCsvImportDialogAsync()
    {
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<DataSyncImportDialog>("นำเข้าข้อมูล NAV (CSV)", options);
        await dialogRef.Result;
        await LoadSettingsAsync();
    }
}
