using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Execution;

public sealed class TranchePlannerService(
    ITaxProfileRepository taxProfileRepository,
    IFundMasterRepository fundMasterRepository,
    IFundScoreRepository fundScoreRepository,
    IMarketIndicatorRepository marketIndicatorRepository,
    ITaxLotRepository taxLotRepository,
    IHolidayCalendarService holidayCalendarService,
    ICutoffAndMaturityService cutoffService,
    IDipSignalEvaluator dipEvaluator) : ITranchePlannerService
{
    private static readonly TimeSpan ThailandOffset = TimeSpan.FromHours(7);

    public async Task<DecemberExecutionPlan> BuildDecemberPlanAsync(
        DateTimeOffset? asOfNow = null,
        int trancheCount = 4,
        IReadOnlyList<FundAllocationTarget>? customAllocations = null,
        CancellationToken ct = default)
    {
        var nowLocal = (asOfNow ?? DateTimeOffset.Now).ToOffset(ThailandOffset);
        var today = DateOnly.FromDateTime(nowLocal.DateTime);
        var currentTime = TimeOnly.FromDateTime(nowLocal.DateTime);
        var clampedTranches = Math.Clamp(trancheCount, 1, 4);

        var profile = await taxProfileRepository.GetActiveProfileAsync(ct: ct).ConfigureAwait(false);
        var allFunds = await fundMasterRepository.GetAllAsync(ct).ConfigureAwait(false);
        var fundMap = allFunds.ToDictionary(f => f.FundCode, StringComparer.OrdinalIgnoreCase);

        var executedLots = await taxLotRepository.GetByStatusAsync(TaxLotStatus.Executed, profile.TaxYear, ct).ConfigureAwait(false);
        var totalExecuted = Math.Round(executedLots.Sum(x => x.AmountThb), 2);

        var baseTargets = customAllocations is { Count: > 0 }
            ? customAllocations.Where(a => a.TargetAmountThb > 0m && fundMap.ContainsKey(a.FundCode)).ToList()
            : await BuildDefaultTopRankedAllocationsAsync(profile, allFunds, ct).ConfigureAwait(false);

        var totalTargetBudget = customAllocations is { Count: > 0 }
            ? Math.Round(baseTargets.Sum(a => a.TargetAmountThb), 2)
            : profile.TargetBudget;

        var executedByFund = executedLots
            .GroupBy(l => l.FundCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountThb), StringComparer.OrdinalIgnoreCase);

        // Compute remaining amount per selected fund and adjust proportionally if executed lots existed on other funds
        var rawRemainingByFund = new List<(FundMaster Fund, decimal Remaining)>();
        foreach (var target in baseTargets)
        {
            var fund = fundMap[target.FundCode];
            var alreadyBoughtThisFund = executedByFund.TryGetValue(fund.FundCode, out var bought) ? bought : 0m;
            var rem = Math.Max(0m, target.TargetAmountThb - alreadyBoughtThisFund);
            if (rem > 0m)
            {
                rawRemainingByFund.Add((fund, rem));
            }
        }

        var overallRemainingCap = Math.Max(0m, totalTargetBudget - totalExecuted);
        var sumRawRemaining = rawRemainingByFund.Sum(x => x.Remaining);
        var finalRemainingByFund = ScaleToExactRemainingTotal(rawRemainingByFund, sumRawRemaining, overallRemainingCap);

        // Load latest market indicators once
        var latestIndicators = new Dictionary<string, MarketIndicator?>(StringComparer.OrdinalIgnoreCase);
        foreach (var sym in new[] { BenchmarkSymbols.Spx, BenchmarkSymbols.MsciWorld, BenchmarkSymbols.SetEsg, BenchmarkSymbols.UsdThb })
        {
            latestIndicators[sym] = await marketIndicatorRepository.GetLatestAsync(sym, ct).ConfigureAwait(false);
        }

        var cutoffSchedules = new List<FundCutoffSchedule>();
        var dipSignals = new List<DipSignalEvaluation>();
        var plannedTranches = new List<TrancheItem>();
        var warnings = new List<string>();

        var selectedFunds = baseTargets.Select(t => fundMap[t.FundCode]).DistinctBy(f => f.FundCode).ToList();
        var cutoffMap = new Dictionary<string, FundCutoffSchedule>(StringComparer.OrdinalIgnoreCase);
        var dipMap = new Dictionary<string, DipSignalEvaluation>(StringComparer.OrdinalIgnoreCase);

        foreach (var fund in selectedFunds)
        {
            var cutoff = await cutoffService.EvaluateCutoffAsync(fund, profile.TaxYear, nowLocal, ct).ConfigureAwait(false);
            cutoffSchedules.Add(cutoff);
            cutoffMap[fund.FundCode] = cutoff;

            latestIndicators.TryGetValue(fund.BenchmarkSymbol, out var benchmark);
            var dip = dipEvaluator.Evaluate(fund, benchmark, cutoff);
            dipSignals.Add(dip);
            dipMap[fund.FundCode] = dip;

            if (cutoff.AlertLevel is CutoffAlertLevel.Critical or CutoffAlertLevel.Expired)
            {
                warnings.Add($"{fund.FundCode}: {cutoff.NoteTh}");
            }
        }

        foreach (var (fund, remainingAmount) in finalRemainingByFund)
        {
            if (remainingAmount <= 0m) continue;

            var cutoff = cutoffMap[fund.FundCode];
            var dip = dipMap[fund.FundCode];

            if (cutoff.AlertLevel == CutoffAlertLevel.Expired)
            {
                warnings.Add($"กองทุน {fund.FundCode} เลยเวลา Cutoff ปีภาษี {profile.TaxYear} แล้ว (งบคงเหลือ {remainingAmount:N2} บาท ไม่สามารถจัดลงตารางได้)");
                continue;
            }

            var gregorianYear = profile.TaxYear >= 2400 ? profile.TaxYear - 543 : profile.TaxYear;
            var decFirst = new DateOnly(gregorianYear, 12, 1);
            var earliestCandidate = today < decFirst ? decFirst : today;
            if (earliestCandidate == today && currentTime >= fund.EffectiveCutoffTime)
            {
                earliestCandidate = today.AddDays(1);
            }

            var validBizDays = await GetValidBusinessDaysAsync(
                earliestCandidate,
                cutoff.LastTaxEligibleOrderDate,
                fund.HolidayCountries,
                ct).ConfigureAwait(false);

            if (validBizDays.Count == 0)
            {
                warnings.Add($"ไม่พบวันทำการที่เปิดซื้อขายทันก่อน Cutoff สำหรับ {fund.FundCode}");
                continue;
            }

            var chosenDates = PickDistributedTrancheDates(validBizDays, clampedTranches);
            var amounts = SplitAmountWithDipWeighting(remainingAmount, chosenDates.Count, dip.Signal);

            for (int i = 0; i < chosenDates.Count; i++)
            {
                if (amounts[i] <= 0m) continue;

                plannedTranches.Add(new TrancheItem(
                    TrancheNo: i + 1,
                    TargetDate: chosenDates[i],
                    FundCode: fund.FundCode,
                    Category: fund.Category,
                    PlannedAmountThb: amounts[i],
                    Signal: dip.Signal,
                    SignalReasonTh: dip.ReasonTh,
                    LastTaxEligibleOrderDate: cutoff.LastTaxEligibleOrderDate,
                    CutoffTime: cutoff.CutoffTime,
                    CutoffAlert: cutoff.AlertLevel,
                    RemainingBusinessDaysToCutoff: cutoff.RemainingBusinessDays));
            }
        }

        var orderedTranches = plannedTranches
            .OrderBy(t => t.TargetDate)
            .ThenBy(t => t.TrancheNo)
            .ThenBy(t => t.FundCode, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rebalancedTranches = RebalanceRemainingTranches(totalTargetBudget, totalExecuted, orderedTranches);

        return new DecemberExecutionPlan(
            TaxYear: profile.TaxYear,
            AsOfDate: today,
            TotalTargetBudgetThb: totalTargetBudget,
            TotalExecutedAmountThb: totalExecuted,
            TotalRemainingBudgetThb: overallRemainingCap,
            TrancheCount: clampedTranches,
            CutoffSchedules: cutoffSchedules,
            DipSignals: dipSignals,
            Tranches: rebalancedTranches,
            Warnings: warnings);
    }

    public IReadOnlyList<TrancheItem> RebalanceRemainingTranches(
        decimal targetBudgetThb,
        decimal totalExecutedAmountThb,
        IReadOnlyList<TrancheItem> unexecutedTranches)
    {
        var remainingBudget = Math.Round(targetBudgetThb - totalExecutedAmountThb, 2);
        if (remainingBudget <= 0m || unexecutedTranches is null || unexecutedTranches.Count == 0)
        {
            return [];
        }

        var active = unexecutedTranches.Where(t => t.PlannedAmountThb > 0m).ToList();
        if (active.Count == 0) return [];

        var currentSum = Math.Round(active.Sum(t => t.PlannedAmountThb), 2);
        var delta = remainingBudget - currentSum;

        if (delta == 0m)
        {
            return active;
        }

        // Under-executed (delta > 0): roll shortfall into next BUY DIP tranche if one exists
        if (delta > 0m)
        {
            var dipIndex = active.FindIndex(t => t.Signal == DipActionSignal.BuyDip);
            if (dipIndex >= 0)
            {
                var copy = active.ToList();
                copy[dipIndex] = copy[dipIndex] with
                {
                    PlannedAmountThb = Math.Round(copy[dipIndex].PlannedAmountThb + delta, 2)
                };
                return copy;
            }
        }

        // Over-executed (delta < 0) or Under-executed without a BUY DIP tranche: scale proportionally across remaining tranches
        var result = new List<TrancheItem>(active.Count);
        decimal allocated = 0m;
        for (int i = 0; i < active.Count; i++)
        {
            decimal adjustedAmount;
            if (i == active.Count - 1)
            {
                adjustedAmount = Math.Max(0m, Math.Round(remainingBudget - allocated, 2));
            }
            else
            {
                adjustedAmount = Math.Max(0m, Math.Round(remainingBudget * (active[i].PlannedAmountThb / currentSum), 2));
                allocated += adjustedAmount;
            }

            if (adjustedAmount > 0m)
            {
                result.Add(active[i] with { PlannedAmountThb = adjustedAmount });
            }
        }

        return result;
    }

    private async Task<List<FundAllocationTarget>> BuildDefaultTopRankedAllocationsAsync(
        TaxProfile profile,
        IReadOnlyList<FundMaster> allFunds,
        CancellationToken ct)
    {
        var scores = await fundScoreRepository.GetAllAsync(ct).ConfigureAwait(false);
        var scoreByCode = scores.ToDictionary(s => s.FundCode, s => s.FinalScore, StringComparer.OrdinalIgnoreCase);

        var esgBudget = Math.Round(profile.TargetBudget * (Math.Clamp(profile.EsgSharePct, 0m, 100m) / 100m), 2);
        var rmfBudget = Math.Round(profile.TargetBudget - esgBudget, 2);

        var targets = new List<FundAllocationTarget>(2);

        var bestThaiEsg = allFunds
            .Where(f => f.IsThaiEsg)
            .OrderByDescending(f => scoreByCode.GetValueOrDefault(f.FundCode, 50m))
            .ThenBy(f => f.TotalFeeDragPct)
            .FirstOrDefault();

        if (bestThaiEsg is not null && esgBudget > 0m)
        {
            targets.Add(new FundAllocationTarget(bestThaiEsg.FundCode, esgBudget));
        }

        var bestForeignRmf = allFunds
            .Where(f => f.IsForeignRmf)
            .OrderByDescending(f => scoreByCode.GetValueOrDefault(f.FundCode, 50m))
            .ThenBy(f => f.TotalFeeDragPct)
            .FirstOrDefault();

        if (bestForeignRmf is not null && rmfBudget > 0m)
        {
            targets.Add(new FundAllocationTarget(bestForeignRmf.FundCode, rmfBudget));
        }

        return targets;
    }

    private static List<(FundMaster Fund, decimal Remaining)> ScaleToExactRemainingTotal(
        List<(FundMaster Fund, decimal Remaining)> items,
        decimal sumRaw,
        decimal targetRemainingTotal)
    {
        if (items.Count == 0 || targetRemainingTotal <= 0m || sumRaw <= 0m)
        {
            return [];
        }

        if (sumRaw <= targetRemainingTotal)
        {
            return items;
        }

        var scaled = new List<(FundMaster Fund, decimal Remaining)>(items.Count);
        decimal running = 0m;
        for (int i = 0; i < items.Count; i++)
        {
            var amt = i == items.Count - 1
                ? Math.Max(0m, targetRemainingTotal - running)
                : Math.Round(targetRemainingTotal * (items[i].Remaining / sumRaw), 2);

            running += amt;
            scaled.Add((items[i].Fund, amt));
        }

        return scaled;
    }

    private async Task<List<DateOnly>> GetValidBusinessDaysAsync(
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<string> countries,
        CancellationToken ct)
    {
        var result = new List<DateOnly>();
        if (startDate > endDate) return result;

        var activeCountries = countries is { Count: > 0 } ? countries : ["TH"];
        for (var d = startDate; d <= endDate; d = d.AddDays(1))
        {
            if (await holidayCalendarService.IsBusinessDayAsync(d, activeCountries, ct).ConfigureAwait(false))
            {
                result.Add(d);
            }
        }

        return result;
    }

    private static List<DateOnly> PickDistributedTrancheDates(IReadOnlyList<DateOnly> validBizDays, int desiredCount)
    {
        if (validBizDays.Count <= desiredCount)
        {
            return validBizDays.ToList();
        }

        if (desiredCount == 1)
        {
            return [validBizDays[0]];
        }

        // Leave a 1-business-day safety buffer before the absolute final Cutoff date when enough business days exist
        var maxIdx = validBizDays.Count > desiredCount + 1
            ? validBizDays.Count - 2
            : validBizDays.Count - 1;

        var selected = new List<DateOnly>(desiredCount);
        for (int i = 0; i < desiredCount; i++)
        {
            var idx = (int)Math.Round((double)i * maxIdx / (desiredCount - 1));
            var candidate = validBizDays[Math.Clamp(idx, 0, maxIdx)];
            if (selected.Count == 0 || selected[^1] != candidate)
            {
                selected.Add(candidate);
            }
        }

        return selected;
    }

    private static List<decimal> SplitAmountWithDipWeighting(decimal totalAmount, int count, DipActionSignal signal)
    {
        if (count <= 1) return [Math.Round(totalAmount, 2)];

        var weights = new decimal[count];
        for (int i = 0; i < count; i++) weights[i] = 1.0m;

        // Front-load 1st tranche slightly (+30%) on BuyDip; lighten 1st tranche (-30%) on Overbought Wait
        if (signal == DipActionSignal.BuyDip)
        {
            weights[0] = 1.35m;
        }
        else if (signal == DipActionSignal.Wait)
        {
            weights[0] = 0.65m;
        }

        var weightSum = weights.Sum();
        var amounts = new List<decimal>(count);
        decimal allocated = 0m;

        for (int i = 0; i < count; i++)
        {
            if (i == count - 1)
            {
                amounts.Add(Math.Round(totalAmount - allocated, 2));
            }
            else
            {
                var slice = Math.Round(totalAmount * (weights[i] / weightSum), 2);
                allocated += slice;
                amounts.Add(slice);
            }
        }

        return amounts;
    }
}
