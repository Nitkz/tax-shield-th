using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Scoring;

public sealed class QuantMetricsCalculator : IQuantMetricsCalculator
{
    public const int MinimumRequiredDays = 120;
    public const int FullThreeYearThresholdDays = 700;
    private const double TradingDaysPerYear = 252.0;

    public QuantMetricsResult Evaluate(
        IReadOnlyList<NavRecord> navHistory,
        decimal riskFreeRatePct = 2.25m,
        DateOnly? asOfDate = null)
    {
        if (navHistory is null || navHistory.Count == 0)
        {
            return QuantMetricsResult.Insufficient(0);
        }

        var filtered = navHistory
            .Where(n => n.Nav > 0m && (!asOfDate.HasValue || n.Date <= asOfDate.Value))
            .GroupBy(n => n.Date)
            .Select(g => g.Last())
            .OrderBy(n => n.Date)
            .ToList();

        if (filtered.Count < MinimumRequiredDays)
        {
            return QuantMetricsResult.Insufficient(filtered.Count);
        }

        var lastDate = filtered[^1].Date;
        var threeYearsAgo = lastDate.AddYears(-3);
        var window = filtered.Where(n => n.Date >= threeYearsAgo).ToList();

        if (window.Count < MinimumRequiredDays)
        {
            return QuantMetricsResult.Insufficient(window.Count);
        }

        var firstDate = window[0].Date;
        var calendarSpanYears = (lastDate.DayNumber - firstDate.DayNumber) / 365.25;
        var effectiveYears = calendarSpanYears > 0.05
            ? calendarSpanYears
            : (window.Count - 1) / TradingDaysPerYear;

        var isPartialHistory = window.Count < FullThreeYearThresholdDays && calendarSpanYears < 2.85;

        // 1. Max Drawdown (Peak-to-Trough as positive percentage, e.g. 8.50 means -8.50% drop)
        decimal peak = window[0].Nav;
        decimal maxDrawdownPct = 0m;
        for (int i = 0; i < window.Count; i++)
        {
            var nav = window[i].Nav;
            if (nav > peak)
            {
                peak = nav;
            }
            else if (peak > 0m)
            {
                var ddPct = ((peak - nav) / peak) * 100m;
                if (ddPct > maxDrawdownPct)
                {
                    maxDrawdownPct = ddPct;
                }
            }
        }

        // 2. Annualized Return (CAGR over observed period)
        var startNav = (double)window[0].Nav;
        var endNav = (double)window[^1].Nav;
        var annualizedReturn = (Math.Pow(endNav / startNav, 1.0 / effectiveYears) - 1.0) * 100.0;

        // 3. Annualized Volatility (Sample StdDev of daily simple returns * sqrt(252))
        var dailyReturns = new double[window.Count - 1];
        double sumReturns = 0.0;
        for (int i = 1; i < window.Count; i++)
        {
            var prev = (double)window[i - 1].Nav;
            var curr = (double)window[i].Nav;
            var r = (curr - prev) / prev;
            dailyReturns[i - 1] = r;
            sumReturns += r;
        }

        double meanReturn = sumReturns / dailyReturns.Length;
        double sumSquaredDiff = 0.0;
        for (int i = 0; i < dailyReturns.Length; i++)
        {
            var diff = dailyReturns[i] - meanReturn;
            sumSquaredDiff += diff * diff;
        }

        var sampleVariance = dailyReturns.Length > 1
            ? sumSquaredDiff / (dailyReturns.Length - 1)
            : 0.0;
        var annualizedVolatility = Math.Sqrt(sampleVariance) * Math.Sqrt(TradingDaysPerYear) * 100.0;

        var annReturnDec = Math.Round((decimal)annualizedReturn, 2);
        var annVolDec = Math.Round((decimal)annualizedVolatility, 2);

        // 4. Sharpe Ratio with Zero-Volatility Guard
        decimal sharpeRatio;
        if (annVolDec < 0.01m)
        {
            var excess = annReturnDec - riskFreeRatePct;
            sharpeRatio = excess > 0.05m ? 3.00m : excess < -0.05m ? -3.00m : 0.00m;
        }
        else
        {
            sharpeRatio = Math.Round((annReturnDec - riskFreeRatePct) / annVolDec, 2);
        }

        return new QuantMetricsResult(
            HasSufficientData: true,
            DataDaysCount: window.Count,
            CoverageYears: Math.Round((decimal)effectiveYears, 2),
            IsPartialHistory: isPartialHistory,
            AnnualizedReturnPct: annReturnDec,
            AnnualizedVolatilityPct: annVolDec,
            MaxDrawdownPct: Math.Round(maxDrawdownPct, 2),
            SharpeRatio: sharpeRatio);
    }
}
