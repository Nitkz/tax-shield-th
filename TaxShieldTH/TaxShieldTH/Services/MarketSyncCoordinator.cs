using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services;

public sealed class MarketSyncCoordinator(
    IDataSyncOrchestrator dataSyncOrchestrator,
    IFundRankingOrchestrator fundRankingOrchestrator)
{
    private readonly object _lock = new();
    private bool _isRunning;
    private MarketSyncProgress _latest = new(0, 0, string.Empty, IsCompleted: true, Succeeded: true, dataSyncOrchestrator.ActiveDataMode, 0, string.Empty, []);

    public MarketSyncProgress GetSnapshot()
    {
        lock (_lock)
        {
            return _latest;
        }
    }

    public MarketSyncProgress StartIfNotRunning(bool forceRefresh)
    {
        lock (_lock)
        {
            if (_isRunning)
            {
                return _latest;
            }

            _isRunning = true;
            _latest = new MarketSyncProgress(0, 1, "INIT", IsCompleted: false, Succeeded: true, dataSyncOrchestrator.ActiveDataMode, 0, "กำลังเริ่มซิงก์ข้อมูลตลาดและกองทุน...", []);
        }

        var progress = new Progress<MarketSyncProgress>(p =>
        {
            lock (_lock)
            {
                _latest = p;
            }
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var report = await dataSyncOrchestrator.SyncAllAsync(forceRefresh, asOfDate: null, progress, CancellationToken.None).ConfigureAwait(false);
                lock (_lock)
                {
                    _latest = _latest with
                    {
                        CurrentStep = _latest.TotalSteps,
                        CurrentTarget = "SCORING",
                        TotalRecordsUpserted = report.TotalRecordsUpserted,
                        Message = "กำลังคำนวณคะแนนกองทุนทั้งหมดใหม่...",
                        Warnings = report.Warnings
                    };
                }

                await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: CancellationToken.None).ConfigureAwait(false);

                lock (_lock)
                {
                    _latest = new MarketSyncProgress(
                        CurrentStep: _latest.TotalSteps,
                        TotalSteps: _latest.TotalSteps,
                        CurrentTarget: "DONE",
                        IsCompleted: true,
                        Succeeded: true,
                        ActiveMode: report.ActiveMode,
                        TotalRecordsUpserted: report.TotalRecordsUpserted,
                        Message: $"ซิงก์ตลาดและคำนวณคะแนนกองทุนสำเร็จ (อัปเดต {report.TotalRecordsUpserted:N0} แถว)",
                        Warnings: report.Warnings);
                }
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    _latest = _latest with
                    {
                        IsCompleted = true,
                        Succeeded = false,
                        Message = $"ซิงก์ข้อมูลไม่สำเร็จ: {ex.Message}"
                    };
                }
            }
            finally
            {
                lock (_lock)
                {
                    _isRunning = false;
                }
            }
        });

        return GetSnapshot();
    }
}
