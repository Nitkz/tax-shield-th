using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Execution;

public sealed class DipSignalEvaluator : IDipSignalEvaluator
{
    public const int MandatoryOverrideDaysThreshold = 3;
    public const decimal DipRsiThreshold = 40.0m;
    public const decimal OverboughtRsiThreshold = 70.0m;

    public DipSignalEvaluation Evaluate(
        FundMaster fund,
        MarketIndicator? benchmarkLatest,
        FundCutoffSchedule cutoff)
    {
        if (cutoff.AlertLevel == CutoffAlertLevel.Expired || cutoff.RemainingBusinessDays <= 0)
        {
            return new DipSignalEvaluation(
                fund.FundCode,
                fund.BenchmarkSymbol,
                benchmarkLatest?.Close,
                benchmarkLatest?.Sma20,
                benchmarkLatest?.Rsi14,
                DipActionSignal.Wait,
                RecommendedTrancheMultiplier: 0m,
                ReasonTh: $"หมดเวลาปิดรับคำสั่งซื้อของปีภาษีนี้แล้ว ({cutoff.LastTaxEligibleOrderDate:yyyy-MM-dd} {cutoff.CutoffTime:HH:mm} น.)");
        }

        // Rule 1: Mandatory Deadline Override takes precedence over all market timing signals
        if (cutoff.RemainingBusinessDays <= MandatoryOverrideDaysThreshold)
        {
            return new DipSignalEvaluation(
                fund.FundCode,
                fund.BenchmarkSymbol,
                benchmarkLatest?.Close,
                benchmarkLatest?.Sma20,
                benchmarkLatest?.Rsi14,
                DipActionSignal.MandatoryDeadlineOverride,
                RecommendedTrancheMultiplier: 1.00m,
                ReasonTh: $"เหลือเวลาเพียง {cutoff.RemainingBusinessDays} วันทำการก่อน Cutoff ({cutoff.LastTaxEligibleOrderDate:yyyy-MM-dd}) — บังคับเข้าซื้อเพื่อล็อกส่วนลดภาษี 25% ทันที");
        }

        // Rule 2: Low-volatility Bond funds do not require equity dip timing
        if (fund.Category == FundCategory.ThaiESG_Bond ||
            string.IsNullOrWhiteSpace(fund.BenchmarkSymbol) ||
            fund.BenchmarkSymbol.Equals(BenchmarkSymbols.None, StringComparison.OrdinalIgnoreCase))
        {
            return new DipSignalEvaluation(
                fund.FundCode,
                BenchmarkSymbols.None,
                LatestClose: null,
                Sma20: null,
                Rsi14: null,
                DipActionSignal.Scheduled,
                RecommendedTrancheMultiplier: 1.00m,
                ReasonTh: "กองทุนตราสารหนี้ความผันผวนต่ำ แนะนำทยอยซื้อตามตารางมาตรฐาน");
        }

        if (benchmarkLatest is null)
        {
            return new DipSignalEvaluation(
                fund.FundCode,
                fund.BenchmarkSymbol,
                LatestClose: null,
                Sma20: null,
                Rsi14: null,
                DipActionSignal.Scheduled,
                RecommendedTrancheMultiplier: 1.00m,
                ReasonTh: $"ยังไม่มีข้อมูลดัชนี {fund.BenchmarkSymbol} ล่าสุด แนะนำทยอยซื้อตามตาราง");
        }

        bool isBelowSma20 = benchmarkLatest.Sma20 is > 0m && benchmarkLatest.Close < benchmarkLatest.Sma20.Value;
        bool isLowRsi = benchmarkLatest.Rsi14.HasValue && benchmarkLatest.Rsi14.Value < DipRsiThreshold;

        // Rule 3: Dip Trigger (Close < SMA20 OR RSI14 < 40)
        if (isBelowSma20 || isLowRsi)
        {
            var triggers = new List<string>(2);
            if (isBelowSma20) triggers.Add($"ราคาปิด ({benchmarkLatest.Close:N2}) ต่ำกว่า SMA20 ({benchmarkLatest.Sma20:N2})");
            if (isLowRsi) triggers.Add($"RSI14 ({benchmarkLatest.Rsi14:N1}) ต่ำกว่า {DipRsiThreshold:0}");

            return new DipSignalEvaluation(
                fund.FundCode,
                fund.BenchmarkSymbol,
                benchmarkLatest.Close,
                benchmarkLatest.Sma20,
                benchmarkLatest.Rsi14,
                DipActionSignal.BuyDip,
                RecommendedTrancheMultiplier: 1.25m,
                ReasonTh: $"จังหวะย่อตัว ({fund.BenchmarkSymbol}: {string.Join(" และ ", triggers)}) แนะนำเข้าซื้อสะสมเพิ่ม");
        }

        // Rule 4: Overbought Caution when ample time (> 5 business days) remains before Cutoff
        if (benchmarkLatest.Rsi14.HasValue &&
            benchmarkLatest.Rsi14.Value > OverboughtRsiThreshold &&
            cutoff.RemainingBusinessDays > 5)
        {
            return new DipSignalEvaluation(
                fund.FundCode,
                fund.BenchmarkSymbol,
                benchmarkLatest.Close,
                benchmarkLatest.Sma20,
                benchmarkLatest.Rsi14,
                DipActionSignal.Wait,
                RecommendedTrancheMultiplier: 0.75m,
                ReasonTh: $"ดัชนี {fund.BenchmarkSymbol} ร้อนแรงระยะสั้น (RSI14 = {benchmarkLatest.Rsi14:N1} > 70) และยังเหลือเวลา {cutoff.RemainingBusinessDays} วันทำการ แนะนำชะลอไม้เสริมรอดูจังหวะ");
        }

        // Rule 5: Normal Scheduled DCA
        return new DipSignalEvaluation(
            fund.FundCode,
            fund.BenchmarkSymbol,
            benchmarkLatest.Close,
            benchmarkLatest.Sma20,
            benchmarkLatest.Rsi14,
            DipActionSignal.Scheduled,
            RecommendedTrancheMultiplier: 1.00m,
            ReasonTh: $"ดัชนี {fund.BenchmarkSymbol} เคลื่อนไหวปกติ (Close {benchmarkLatest.Close:N2}, RSI14 {benchmarkLatest.Rsi14:N1}) แนะนำทยอยซื้อตามตาราง");
    }
}
