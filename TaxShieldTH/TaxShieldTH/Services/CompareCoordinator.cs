using System.Collections.Concurrent;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services;

public sealed class CompareCoordinator(
    ITaxFundCatalogRepository catalogRepository,
    ISecFundApiClient secFundApiClient,
    ITaxFundComparisonService comparisonService)
{
    private readonly ConcurrentDictionary<string, CompareSyncProgress> _jobs = new(StringComparer.Ordinal);

    public CompareSyncProgress? GetProgress(string jobId) =>
        string.IsNullOrWhiteSpace(jobId) ? null : _jobs.GetValueOrDefault(jobId);

    public CompareSyncProgress StartCompare(IReadOnlyList<string> fundCodesOrProjIds, ComparisonTimeframe timeframe)
    {
        var targets = fundCodesOrProjIds.Where(x => !string.IsNullOrWhiteSpace(x)).Take(4).ToList();
        var jobId = Guid.NewGuid().ToString("N")[..12];
        var totalSteps = targets.Count + 1;

        var initial = new CompareSyncProgress(
            JobId: jobId,
            CurrentStep: 0,
            TotalSteps: totalSteps,
            CurrentFundCode: string.Empty,
            IsCompleted: false,
            Succeeded: true,
            Message: "กำลังเตรียมข้อมูลกองทุนที่เลือก...");

        _jobs[jobId] = initial;

        _ = Task.Run(async () =>
        {
            try
            {
                var resolvedCodes = new List<string>(targets.Count);
                for (int i = 0; i < targets.Count; i++)
                {
                    var idOrCode = targets[i].Trim();
                    var catalogItem = await catalogRepository.GetByProjIdAsync(idOrCode).ConfigureAwait(false)
                        ?? await catalogRepository.GetByFundCodeAsync(idOrCode).ConfigureAwait(false);

                    var displayCode = catalogItem?.FundCode ?? idOrCode.ToUpperInvariant();
                    _jobs[jobId] = new CompareSyncProgress(
                        jobId,
                        CurrentStep: i + 1,
                        TotalSteps: totalSteps,
                        CurrentFundCode: displayCode,
                        IsCompleted: false,
                        Succeeded: true,
                        Message: $"กำลังซิงก์ข้อมูลเชิงลึก & NAV กองทุน {displayCode} ({i + 1}/{targets.Count})...");

                    if (catalogItem is not null && !catalogItem.IsDeepSynced)
                    {
                        var synced = await secFundApiClient.DeepSyncTaxFundAsync(catalogItem.ProjId).ConfigureAwait(false);
                        if (synced is not null)
                        {
                            resolvedCodes.Add(synced.FundCode);
                            continue;
                        }
                    }

                    resolvedCodes.Add(displayCode);
                }

                _jobs[jobId] = new CompareSyncProgress(
                    jobId,
                    CurrentStep: totalSteps,
                    TotalSteps: totalSteps,
                    CurrentFundCode: string.Empty,
                    IsCompleted: false,
                    Succeeded: true,
                    Message: "กำลังคำนวณกราฟ Base-100, ความเสี่ยง และ Correlation Matrix...");

                var result = await comparisonService.CompareAsync(resolvedCodes, timeframe).ConfigureAwait(false);

                _jobs[jobId] = new CompareSyncProgress(
                    jobId,
                    CurrentStep: totalSteps,
                    TotalSteps: totalSteps,
                    CurrentFundCode: string.Empty,
                    IsCompleted: true,
                    Succeeded: true,
                    Message: "คำนวณเปรียบเทียบเสร็จสมบูรณ์",
                    Result: result);
            }
            catch (Exception ex)
            {
                _jobs[jobId] = new CompareSyncProgress(
                    jobId,
                    CurrentStep: totalSteps,
                    TotalSteps: totalSteps,
                    CurrentFundCode: string.Empty,
                    IsCompleted: true,
                    Succeeded: false,
                    Message: $"คำนวณเปรียบเทียบไม่สำเร็จ: {ex.Message}");
            }
        });

        return initial;
    }
}
