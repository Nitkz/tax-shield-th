using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Client.Components.Shared;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Layout;

public partial class MainLayout : LayoutComponentBase, IDisposable
{
    private const int SyncCooldownTotalSeconds = 180;

    [Inject] private SystemStatusGrpc.SystemStatusGrpcClient StatusClient { get; set; } = default!;
    [Inject] private DataSyncGrpc.DataSyncGrpcClient DataSyncClient { get; set; } = default!;
    [Inject] private IDialogService DialogService { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private readonly MudTheme _theme = TaxShieldTheme.Create();
    private CancellationTokenSource? _cooldownCts;
    private bool _drawerOpen = true;
    private bool _isDarkMode;
    private bool _isSyncing;
    private int _cooldownSecondsLeft;
    private string _activeMode = "Zero-Key Ready";

    protected string DarkModeIcon =>
        _isDarkMode ? Icons.Material.Filled.LightMode : Icons.Material.Filled.DarkMode;

    protected string SyncButtonLabel =>
        _isSyncing
            ? "กำลังซิงก์..."
            : _cooldownSecondsLeft > 0
                ? $"Cooldown ({_cooldownSecondsLeft / 60}:{_cooldownSecondsLeft % 60:00})"
                : "Sync Market Data";

    protected override async Task OnInitializedAsync()
    {
        try
        {
            var status = await StatusClient.GetStatusAsync(new GetStatusRequest());
            _activeMode = status.DataMode;
        }
        catch
        {
            // Keep default label if server status isn't reachable yet
        }
    }

    protected void ToggleDrawer() => _drawerOpen = !_drawerOpen;

    protected void ToggleDarkMode() => _isDarkMode = !_isDarkMode;

    protected async Task SyncMarketDataAsync()
    {
        if (_isSyncing || _cooldownSecondsLeft > 0) return;

        _isSyncing = true;
        try
        {
            var report = await DataSyncClient.SyncAllDataAsync(new SyncAllDataRequest { ForceRefresh = true });
            _activeMode = report.ActiveMode;
            Snackbar.Add(
                $"ซิงก์ตลาดและคำนวณคะแนนกองทุนสำเร็จ (อัปเดต {report.TotalRecordsUpserted:N0} แถว)",
                report.Warnings.Count == 0 ? Severity.Success : Severity.Warning);

            StartSyncCooldown();
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ซิงก์ข้อมูลไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void StartSyncCooldown()
    {
        _cooldownCts?.Cancel();
        _cooldownCts?.Dispose();
        _cooldownCts = new CancellationTokenSource();
        _cooldownSecondsLeft = SyncCooldownTotalSeconds;
        _ = RunCooldownLoopAsync(_cooldownCts.Token);
    }

    private async Task RunCooldownLoopAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (_cooldownSecondsLeft > 0 && await timer.WaitForNextTickAsync(token))
            {
                _cooldownSecondsLeft--;
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal disposal cancellation
        }
    }

    protected async Task OpenDataSettingsDialogAsync()
    {
        var options = new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true };
        var dialogRef = await DialogService.ShowAsync<DataSyncImportDialog>("นำเข้าข้อมูล NAV (CSV)", options);
        await dialogRef.Result;
    }

    public void Dispose()
    {
        _cooldownCts?.Cancel();
        _cooldownCts?.Dispose();
    }
}
