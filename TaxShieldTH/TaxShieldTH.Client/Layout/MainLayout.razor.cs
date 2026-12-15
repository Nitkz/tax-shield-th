using Microsoft.AspNetCore.Components;
using MudBlazor;
using TaxShieldTH.Contracts.Grpc;

namespace TaxShieldTH.Client.Layout;

public partial class MainLayout : LayoutComponentBase, IDisposable
{
    private const int SyncCooldownTotalSeconds = 180;

    [Inject] private SystemStatusGrpc.SystemStatusGrpcClient StatusClient { get; set; } = default!;
    [Inject] private DataSyncGrpc.DataSyncGrpcClient DataSyncClient { get; set; } = default!;
    [Inject] private ISnackbar Snackbar { get; set; } = default!;

    private readonly MudTheme _theme = TaxShieldTheme.Create();
    private CancellationTokenSource? _cooldownCts;
    private bool _drawerOpen = true;
    private bool _isDarkMode;
    private bool _isSyncing;
    private int _cooldownSecondsLeft;
    private string _activeMode = "Zero-Key Ready";
    private MarketSyncProgressDto? _syncProgress;

    protected double SyncProgressPct =>
        _syncProgress is { TotalSteps: > 0 }
            ? Math.Clamp((_syncProgress.CurrentStep * 100.0) / _syncProgress.TotalSteps, 0.0, 100.0)
            : 0.0;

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
        _syncProgress = null;
        StateHasChanged();

        try
        {
            _syncProgress = await DataSyncClient.StartSyncAllDataAsync(new SyncAllDataRequest { ForceRefresh = true });
            StateHasChanged();

            while (_syncProgress is not null && !_syncProgress.IsCompleted)
            {
                await Task.Delay(350);
                _syncProgress = await DataSyncClient.GetSyncAllDataProgressAsync(new GetApiKeyStatusRequest());
                StateHasChanged();
            }

            if (_syncProgress is not null)
            {
                _activeMode = _syncProgress.ActiveMode;
                var severity = !_syncProgress.Succeeded
                    ? Severity.Error
                    : _syncProgress.Warnings.Count == 0
                        ? Severity.Success
                        : Severity.Warning;
                Snackbar.Add(_syncProgress.Message, severity);
            }

            StartSyncCooldown();
        }
        catch (Exception ex)
        {
            Snackbar.Add($"ซิงก์ข้อมูลไม่สำเร็จ: {ex.Message}", Severity.Error);
        }
        finally
        {
            _isSyncing = false;
            _syncProgress = null;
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

    public void Dispose()
    {
        _cooldownCts?.Cancel();
        _cooldownCts?.Dispose();
    }
}
