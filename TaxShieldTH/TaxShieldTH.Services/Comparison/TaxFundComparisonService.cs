using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Comparison;

public sealed class TaxFundComparisonService(
    IFundMasterRepository fundMasterRepository,
    INavRecordRepository navRecordRepository,
    ITaxProfileRepository taxProfileRepository,
    IMarketIndicatorRepository marketIndicatorRepository,
    ITaxShieldCalculator taxShieldCalculator,
    IQuantMetricsCalculator quantMetricsCalculator,
    IFundScoringEngine fundScoringEngine) : ITaxFundComparisonService
{
    private const decimal FeeBaselineInvestmentThb = 100_000m;

    public async Task<TaxFundComparisonResult> CompareAsync(
        IReadOnlyList<string> fundCodes,
        ComparisonTimeframe timeframe = ComparisonTimeframe.Y1,
        DateOnly? asOfDate = null,
        CancellationToken ct = default)
    {
        var normalizedCodes = (fundCodes ?? [])
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToList();

        if (normalizedCodes.Count < 2)
        {
            throw new ArgumentException("ต้องเลือกกองทุนลดหย่อนภาษีอย่างน้อย 2 กองทุน (สูงสุด 4 กองทุน)", nameof(fundCodes));
        }

        var refDate = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var warnings = new List<string>();

        var profile = await taxProfileRepository.GetActiveProfileAsync(ct: ct).ConfigureAwait(false)
            ?? new TaxProfile { TaxYear = 2569, NetIncomeBeforeDeduction = 1_200_000m, BirthDate = new DateOnly(1988, 1, 1) };

        var taxCushionPct = taxShieldCalculator.CalculateTaxCushionPct(FeeBaselineInvestmentThb, profile);
        var breakEvenFloorIndex = Math.Round(100m - taxCushionPct, 2);

        var latestUsdThb = await marketIndicatorRepository.GetLatestAsync("USDTHB", ct).ConfigureAwait(false);
        var fxSignal = fundScoringEngine.EvaluateFxSignal(latestUsdThb);

        var loadedFunds = new List<FundMaster>();
        var navSeriesByFund = new Dictionary<string, IReadOnlyList<NavRecord>>(StringComparer.OrdinalIgnoreCase);

        foreach (var code in normalizedCodes)
        {
            var fund = await fundMasterRepository.GetByCodeAsync(code, ct).ConfigureAwait(false);
            if (fund is null)
            {
                warnings.Add($"ไม่พบข้อมูลกองทุน {code} ในระบบ");
                continue;
            }

            var navs = await navRecordRepository.GetRangeAsync(fund.FundCode, toDate: refDate, ct: ct).ConfigureAwait(false);
            var orderedNavs = navs
                .Where(n => n.Nav > 0m)
                .GroupBy(n => n.Date)
                .Select(g => g.Last())
                .OrderBy(n => n.Date)
                .ToList();

            loadedFunds.Add(fund);
            navSeriesByFund[fund.FundCode] = orderedNavs;

            if (orderedNavs.Count < 2)
            {
                warnings.Add($"กองทุน {fund.FundCode} มีข้อมูล NAV น้อยกว่า 2 วันทำการ — กราฟและตัวชี้วัดบางส่วนอาจเป็น 0");
            }
        }

        if (loadedFunds.Count < 2)
        {
            return new TaxFundComparisonResult(
                timeframe,
                refDate,
                refDate,
                breakEvenFloorIndex,
                [],
                [],
                new Dictionary<string, string>(),
                [],
                warnings);
        }

        var (commonStart, commonEnd, normalizedSeries) = BuildNormalizedOverlay(loadedFunds, navSeriesByFund, timeframe, refDate, warnings);

        var rows = new List<TaxFundComparisonRow>(loadedFunds.Count);
        foreach (var fund in loadedFunds)
        {
            var navs = navSeriesByFund[fund.FundCode];
            rows.Add(BuildComparisonRow(fund, navs, profile, taxCushionPct, fxSignal, refDate));
        }

        var winners = DetermineWinners(rows);
        var correlations = BuildCorrelationMatrix(loadedFunds, navSeriesByFund, commonStart, commonEnd);

        return new TaxFundComparisonResult(
            timeframe,
            commonStart,
            commonEnd,
            breakEvenFloorIndex,
            normalizedSeries,
            rows,
            winners,
            correlations,
            warnings);
    }

    private static (DateOnly Start, DateOnly End, IReadOnlyList<NormalizedFundSeries> Series) BuildNormalizedOverlay(
        IReadOnlyList<FundMaster> funds,
        IReadOnlyDictionary<string, IReadOnlyList<NavRecord>> navSeriesByFund,
        ComparisonTimeframe timeframe,
        DateOnly refDate,
        List<string> warnings)
    {
        var fundsWithData = funds.Where(f => navSeriesByFund[f.FundCode].Count >= 2).ToList();
        if (fundsWithData.Count == 0)
        {
            return (refDate, refDate, funds.Select(f => new NormalizedFundSeries(f.FundCode, [])).ToList());
        }

        var minCommonEnd = fundsWithData.Max(f => navSeriesByFund[f.FundCode][^1].Date);
        var maxFirstDate = fundsWithData.Max(f => navSeriesByFund[f.FundCode][0].Date);

        var requestedStart = timeframe switch
        {
            ComparisonTimeframe.M3 => minCommonEnd.AddMonths(-3),
            ComparisonTimeframe.M6 => minCommonEnd.AddMonths(-6),
            ComparisonTimeframe.Y1 => minCommonEnd.AddYears(-1),
            ComparisonTimeframe.Y3 => minCommonEnd.AddYears(-3),
            _ => maxFirstDate
        };

        var commonStart = requestedStart > maxFirstDate ? requestedStart : maxFirstDate;
        if (commonStart >= minCommonEnd)
        {
            commonStart = maxFirstDate;
            if (commonStart >= minCommonEnd)
            {
                warnings.Add("ช่วงเวลาข้อมูล NAV ของกองทุนที่เลือกยังไม่ซ้อนทับกันเพียงพอ");
                return (commonStart, minCommonEnd, funds.Select(f => new NormalizedFundSeries(f.FundCode, [])).ToList());
            }
        }

        var unifiedDates = fundsWithData
            .SelectMany(f => navSeriesByFund[f.FundCode])
            .Select(n => n.Date)
            .Where(d => d >= commonStart && d <= minCommonEnd)
            .Distinct()
            .OrderBy(d => d)
            .ToList();

        if (unifiedDates.Count == 0)
        {
            return (commonStart, minCommonEnd, funds.Select(f => new NormalizedFundSeries(f.FundCode, [])).ToList());
        }

        var resultSeries = new List<NormalizedFundSeries>(funds.Count);
        foreach (var fund in funds)
        {
            var navs = navSeriesByFund[fund.FundCode];
            if (navs.Count < 2)
            {
                resultSeries.Add(new NormalizedFundSeries(fund.FundCode, []));
                continue;
            }

            var byDate = navs.ToDictionary(n => n.Date, n => n.Nav);
            decimal? lastKnown = navs.LastOrDefault(n => n.Date <= unifiedDates[0])?.Nav ?? navs[0].Nav;
            decimal baseNav = lastKnown.Value;

            var points = new List<NormalizedNavPoint>(unifiedDates.Count);
            foreach (var d in unifiedDates)
            {
                if (byDate.TryGetValue(d, out var actual))
                {
                    lastKnown = actual;
                }

                var index = baseNav > 0m ? Math.Round((lastKnown.Value / baseNav) * 100m, 4) : 100m;
                points.Add(new NormalizedNavPoint(d, index));
            }

            resultSeries.Add(new NormalizedFundSeries(fund.FundCode, points));
        }

        return (unifiedDates[0], unifiedDates[^1], resultSeries);
    }

    private TaxFundComparisonRow BuildComparisonRow(
        FundMaster fund,
        IReadOnlyList<NavRecord> navs,
        TaxProfile profile,
        decimal taxCushionPct,
        FxMacroSignal fxSignal,
        DateOnly refDate)
    {
        var quant = quantMetricsCalculator.Evaluate(navs, asOfDate: refDate);
        var score = fundScoringEngine.ScoreFund(fund, quant, taxCushionPct, fxSignal, new DateTimeOffset(refDate.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)));

        var (unlockDate, lockupYears, quotaNote) = ComputeLockupRule(fund, profile, refDate);

        var r3m = ComputeTrailingReturnPct(navs, 3);
        var r6m = ComputeTrailingReturnPct(navs, 6);
        var r1y = ComputeTrailingReturnPct(navs, 12);
        var effectiveCagr5Y = ComputeTaxAdjustedEffectiveCagr5Y(quant.AnnualizedReturnPct, taxCushionPct);

        var maxRecoveryDays = ComputeMaxRecoveryDays(navs);
        var safetyMargin = Math.Round(taxCushionPct - quant.MaxDrawdownPct, 2);
        var sortinoRatio = ComputeSortinoRatio(navs, quant.AnnualizedReturnPct);
        var calmarRatio = quant.MaxDrawdownPct > 0m
            ? Math.Round(quant.AnnualizedReturnPct / quant.MaxDrawdownPct, 2)
            : 0m;

        var annualTer = fund.TotalFeeDragPct;
        var (fiveYearFeeThb, fiveYearFeePct) = ComputeFiveYearFeeDrag(fund.FrontEndFeeActualPct, annualTer, fund.SwitchingOutFeeActualPct);

        var taxType = fund.IsThaiEsg ? TaxFundType.ThaiESG : TaxFundType.RMF;

        return new TaxFundComparisonRow(
            FundCode: fund.FundCode,
            FundNameTh: fund.FundNameTh,
            AmcName: fund.AmcName,
            TaxType: taxType,
            AssetPolicy: fund.AssetPolicy,
            FxPolicy: fund.FxPolicy,
            RiskLevel: fund.RiskLevel,
            TaxCushionPct: Math.Round(taxCushionPct, 2),
            ProjectedUnlockDate: unlockDate,
            LockupYears: lockupYears,
            TaxQuotaNoteTh: quotaNote,
            Return3MPct: r3m,
            Return6MPct: r6m,
            Return1YPct: r1y,
            AnnualizedReturn3YPct: Math.Round(quant.AnnualizedReturnPct, 2),
            TaxAdjustedEffectiveCagr5YPct: effectiveCagr5Y,
            FinalScore: Math.Round(score.FinalScore, 2),
            HistoryPenaltyLabel: score.HistoryStatusBadge,
            MaxDrawdownPct: Math.Round(quant.MaxDrawdownPct, 2),
            TaxCushionSafetyMarginPct: safetyMargin,
            MaxRecoveryDays: maxRecoveryDays,
            AnnualizedVolatilityPct: Math.Round(quant.AnnualizedVolatilityPct, 2),
            SharpeRatio: Math.Round(quant.SharpeRatio, 2),
            SortinoRatio: sortinoRatio,
            CalmarRatio: calmarRatio,
            FrontEndFeePct: Math.Round(fund.FrontEndFeeActualPct, 2),
            AnnualTotalTerPct: Math.Round(annualTer, 2),
            SwitchingOutFeePct: Math.Round(fund.SwitchingOutFeeActualPct, 2),
            FiveYearTotalFeeDragThb: fiveYearFeeThb,
            FiveYearTotalFeeDragPct: fiveYearFeePct);
    }

    private static (DateOnly UnlockDate, decimal LockupYears, string QuotaNoteTh) ComputeLockupRule(
        FundMaster fund,
        TaxProfile profile,
        DateOnly purchaseDate)
    {
        if (fund.IsThaiEsg)
        {
            var unlock = AddYearsSafe(purchaseDate, 5);
            return (unlock, 5.0m, "Thai ESG: วงเงินแยกสูงสุด 30% (ไม่เกิน 300,000 บาท) ถือ 5 ปีวันชนวัน");
        }

        var firstRmf = profile.FirstRmfPurchaseDate ?? purchaseDate;
        var fiveYearsFromFirst = AddYearsSafe(firstRmf, 5);
        var birthDate = profile.BirthDate ?? new DateOnly(1988, 1, 1);
        var age55Date = AddYearsSafe(birthDate, 55);
        var unlockDate = age55Date > fiveYearsFromFirst ? age55Date : fiveYearsFromFirst;
        var years = Math.Max(0m, Math.Round((unlockDate.DayNumber - purchaseDate.DayNumber) / 365.25m, 1));

        return (unlockDate, years, "RMF: วงเงินเกษียณรวม 30% (ไม่เกิน 500,000 บาท) ถือ >= 5 ปี และอายุครบ 55 ปี");
    }

    private static DateOnly AddYearsSafe(DateOnly date, int years)
    {
        var targetYear = date.Year + years;
        if (date.Month == 2 && date.Day == 29 && !DateTime.IsLeapYear(targetYear))
        {
            return new DateOnly(targetYear, 3, 1);
        }
        return new DateOnly(targetYear, date.Month, date.Day);
    }

    private static decimal ComputeTrailingReturnPct(IReadOnlyList<NavRecord> navs, int months)
    {
        if (navs.Count < 2) return 0m;
        var end = navs[^1];
        var targetStartDate = end.Date.AddMonths(-months);
        var start = navs.LastOrDefault(n => n.Date <= targetStartDate);
        if (start is null || start.Nav <= 0m) return 0m;

        return Math.Round(((end.Nav - start.Nav) / start.Nav) * 100m, 2);
    }

    private static decimal ComputeTaxAdjustedEffectiveCagr5Y(decimal nominalAnnualReturnPct, decimal taxCushionPct)
    {
        var netOutlay = 100m - taxCushionPct;
        if (netOutlay <= 0m) return 0m;

        var rate = (double)(nominalAnnualReturnPct / 100m);
        if (rate <= -0.99) rate = -0.99;

        var futureValue = 100.0 * Math.Pow(1.0 + rate, 5);
        var effectiveCagr = (Math.Pow(futureValue / (double)netOutlay, 1.0 / 5.0) - 1.0) * 100.0;
        return Math.Round((decimal)effectiveCagr, 2);
    }

    private static int ComputeMaxRecoveryDays(IReadOnlyList<NavRecord> navs)
    {
        if (navs.Count < 2) return 0;

        decimal peak = navs[0].Nav;
        int currentUnderwaterDays = 0;
        int maxRecoveryDays = 0;

        for (int i = 1; i < navs.Count; i++)
        {
            if (navs[i].Nav >= peak)
            {
                peak = navs[i].Nav;
                if (currentUnderwaterDays > maxRecoveryDays)
                {
                    maxRecoveryDays = currentUnderwaterDays;
                }
                currentUnderwaterDays = 0;
            }
            else
            {
                currentUnderwaterDays++;
                if (currentUnderwaterDays > maxRecoveryDays)
                {
                    maxRecoveryDays = currentUnderwaterDays;
                }
            }
        }

        return maxRecoveryDays;
    }

    private static decimal ComputeSortinoRatio(
        IReadOnlyList<NavRecord> navs,
        decimal annualizedReturnPct,
        decimal riskFreeRatePct = 2.25m)
    {
        if (navs.Count < 30) return 0m;

        var dailyRf = (double)riskFreeRatePct / 100.0 / 252.0;
        double sumSqDownside = 0.0;
        int count = 0;

        for (int i = 1; i < navs.Count; i++)
        {
            var prev = (double)navs[i - 1].Nav;
            var curr = (double)navs[i].Nav;
            if (prev <= 0.0) continue;

            var r = (curr - prev) / prev;
            if (r < dailyRf)
            {
                var diff = r - dailyRf;
                sumSqDownside += diff * diff;
            }
            count++;
        }

        if (count < 2 || sumSqDownside <= 0.0) return 0m;
        var downsideDev = Math.Sqrt(sumSqDownside / count) * Math.Sqrt(252.0) * 100.0;
        if (downsideDev <= 1e-6) return 0m;

        return Math.Round((annualizedReturnPct - riskFreeRatePct) / (decimal)downsideDev, 2);
    }

    private static (decimal TotalThb, decimal TotalPct) ComputeFiveYearFeeDrag(
        decimal frontEndFeePct,
        decimal annualTotalTerPct,
        decimal switchingOutFeePct)
    {
        var frontEndThb = FeeBaselineInvestmentThb * (Math.Max(0m, frontEndFeePct) / 100m);
        var netAfterFrontEnd = FeeBaselineInvestmentThb - frontEndThb;

        var clampedAnnualRate = Math.Clamp((double)(annualTotalTerPct / 100m), 0.0, 0.25);
        var annualDragThb = netAfterFrontEnd * (1m - (decimal)Math.Pow(1.0 - clampedAnnualRate, 5));

        var remaining = netAfterFrontEnd - annualDragThb;
        var switchingThb = remaining * (Math.Max(0m, switchingOutFeePct) / 100m);

        var totalThb = Math.Round(frontEndThb + annualDragThb + switchingThb, 2);
        var totalPct = Math.Round((totalThb / FeeBaselineInvestmentThb) * 100m, 2);
        return (totalThb, totalPct);
    }

    private static Dictionary<string, string> DetermineWinners(IReadOnlyList<TaxFundComparisonRow> rows)
    {
        var winners = new Dictionary<string, string>(StringComparer.Ordinal);
        if (rows.Count == 0) return winners;

        winners[nameof(TaxFundComparisonRow.LockupYears)] = rows.OrderBy(r => r.LockupYears).First().FundCode;
        winners[nameof(TaxFundComparisonRow.Return3MPct)] = rows.OrderByDescending(r => r.Return3MPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.Return6MPct)] = rows.OrderByDescending(r => r.Return6MPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.Return1YPct)] = rows.OrderByDescending(r => r.Return1YPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.AnnualizedReturn3YPct)] = rows.OrderByDescending(r => r.AnnualizedReturn3YPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.TaxAdjustedEffectiveCagr5YPct)] = rows.OrderByDescending(r => r.TaxAdjustedEffectiveCagr5YPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.FinalScore)] = rows.OrderByDescending(r => r.FinalScore).First().FundCode;
        winners[nameof(TaxFundComparisonRow.MaxDrawdownPct)] = rows.OrderBy(r => r.MaxDrawdownPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.TaxCushionSafetyMarginPct)] = rows.OrderByDescending(r => r.TaxCushionSafetyMarginPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.MaxRecoveryDays)] = rows.OrderBy(r => r.MaxRecoveryDays).First().FundCode;
        winners[nameof(TaxFundComparisonRow.AnnualizedVolatilityPct)] = rows.OrderBy(r => r.AnnualizedVolatilityPct).First().FundCode;
        winners[nameof(TaxFundComparisonRow.SharpeRatio)] = rows.OrderByDescending(r => r.SharpeRatio).First().FundCode;
        winners[nameof(TaxFundComparisonRow.SortinoRatio)] = rows.OrderByDescending(r => r.SortinoRatio).First().FundCode;
        winners[nameof(TaxFundComparisonRow.CalmarRatio)] = rows.OrderByDescending(r => r.CalmarRatio).First().FundCode;
        winners[nameof(TaxFundComparisonRow.FiveYearTotalFeeDragThb)] = rows.OrderBy(r => r.FiveYearTotalFeeDragThb).First().FundCode;

        return winners;
    }

    private static IReadOnlyList<PairwiseCorrelationEntry> BuildCorrelationMatrix(
        IReadOnlyList<FundMaster> funds,
        IReadOnlyDictionary<string, IReadOnlyList<NavRecord>> navSeriesByFund,
        DateOnly startDate,
        DateOnly endDate)
    {
        var returnsByFund = new Dictionary<string, Dictionary<DateOnly, double>>(StringComparer.OrdinalIgnoreCase);
        foreach (var fund in funds)
        {
            var navs = navSeriesByFund[fund.FundCode]
                .Where(n => n.Date >= startDate && n.Date <= endDate)
                .ToList();

            var retMap = new Dictionary<DateOnly, double>();
            for (int i = 1; i < navs.Count; i++)
            {
                var prev = (double)navs[i - 1].Nav;
                var curr = (double)navs[i].Nav;
                if (prev > 0.0)
                {
                    retMap[navs[i].Date] = (curr - prev) / prev;
                }
            }
            returnsByFund[fund.FundCode] = retMap;
        }

        var entries = new List<PairwiseCorrelationEntry>();
        for (int i = 0; i < funds.Count; i++)
        {
            for (int j = i + 1; j < funds.Count; j++)
            {
                var codeA = funds[i].FundCode;
                var codeB = funds[j].FundCode;
                var corr = ComputePearson(returnsByFund[codeA], returnsByFund[codeB]);
                entries.Add(new PairwiseCorrelationEntry(codeA, codeB, corr));
            }
        }

        return entries;
    }

    private static decimal ComputePearson(
        IReadOnlyDictionary<DateOnly, double> mapA,
        IReadOnlyDictionary<DateOnly, double> mapB)
    {
        var pairs = new List<(double A, double B)>();
        foreach (var (date, valA) in mapA)
        {
            if (mapB.TryGetValue(date, out var valB))
            {
                pairs.Add((valA, valB));
            }
        }

        if (pairs.Count < 10) return 0m;

        double meanA = pairs.Average(p => p.A);
        double meanB = pairs.Average(p => p.B);

        double cov = 0.0, varA = 0.0, varB = 0.0;
        foreach (var (a, b) in pairs)
        {
            var da = a - meanA;
            var db = b - meanB;
            cov += da * db;
            varA += da * da;
            varB += db * db;
        }

        var denom = Math.Sqrt(varA * varB);
        if (denom <= 1e-12) return 0m;

        var r = Math.Clamp(cov / denom, -1.0, 1.0);
        return Math.Round((decimal)r, 2);
    }
}
