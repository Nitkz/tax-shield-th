using TaxShieldTH.DataCollector.Indicators;
using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.DataCollector.Validation;

public sealed record SeriesValidationResult<T>(
    IReadOnlyList<T> CleanedSeries,
    int OutliersForwardFilled,
    bool HasLowLiquidityWarning,
    IReadOnlyList<string> Warnings);

public sealed class DataValidationService
{
    public const decimal DefaultMarketSpikeThreshold = 0.10m; // 10% max single-day index/FX jump
    public const decimal DefaultNavSpikeThreshold = 0.15m;    // 15% max single-day mutual fund NAV jump
    public const int MaxAllowedConsecutiveFlatDays = 3;

    public SeriesValidationResult<RawPriceBar> ValidateMarketSeries(
        string symbol,
        IEnumerable<RawPriceBar> rawBars,
        decimal maxDailyMoveRatio = DefaultMarketSpikeThreshold)
    {
        var ordered = rawBars
            .Where(b => b.Close > 0m)
            .GroupBy(b => b.Date)
            .Select(g => g.Last())
            .OrderBy(b => b.Date)
            .ToList();

        if (ordered.Count <= 1)
        {
            return new SeriesValidationResult<RawPriceBar>(ordered, 0, false, []);
        }

        var cleaned = new List<RawPriceBar>(ordered.Count) { ordered[0] };
        var warnings = new List<string>();
        int outliersFilled = 0;
        int consecutiveFlatDays = 0;
        int maxObservedFlatStreak = 0;

        for (int i = 1; i < ordered.Count; i++)
        {
            var prevCleanClose = cleaned[i - 1].Close;
            var current = ordered[i];
            var deltaRatio = Math.Abs((current.Close - prevCleanClose) / prevCleanClose);

            if (deltaRatio > maxDailyMoveRatio)
            {
                outliersFilled++;
                warnings.Add(
                    $"[{symbol}] Outlier detected on {current.Date:yyyy-MM-dd}: Close {current.Close:N4} jumped {deltaRatio * 100m:0.00}% from {prevCleanClose:N4} (> {maxDailyMoveRatio * 100m:0}%). Forward-filled with {prevCleanClose:N4}.");
                cleaned.Add(new RawPriceBar(current.Date, prevCleanClose));
            }
            else
            {
                if (current.Close == prevCleanClose)
                {
                    consecutiveFlatDays++;
                    if (consecutiveFlatDays > maxObservedFlatStreak)
                    {
                        maxObservedFlatStreak = consecutiveFlatDays;
                    }
                }
                else
                {
                    consecutiveFlatDays = 0;
                }

                cleaned.Add(current);
            }
        }

        bool lowLiquidity = maxObservedFlatStreak > MaxAllowedConsecutiveFlatDays;
        if (lowLiquidity)
        {
            warnings.Add($"[{symbol}] LowLiquidityWarning: ราคาปิดไม่เปลี่ยนแปลงติดต่อกัน {maxObservedFlatStreak} วันทำการ (> {MaxAllowedConsecutiveFlatDays} วัน)");
        }

        return new SeriesValidationResult<RawPriceBar>(cleaned, outliersFilled, lowLiquidity, warnings);
    }

    public SeriesValidationResult<NavRecord> ValidateNavSeries(
        string fundCode,
        IEnumerable<NavRecord> navRecords,
        decimal? anchorPreviousNav = null,
        decimal maxDailyMoveRatio = DefaultNavSpikeThreshold)
    {
        var ordered = navRecords
            .Where(n => n.Nav > 0m)
            .GroupBy(n => n.Date)
            .Select(g => g.Last())
            .OrderBy(n => n.Date)
            .ToList();

        if (ordered.Count == 0)
        {
            return new SeriesValidationResult<NavRecord>([], 0, false, []);
        }

        var cleaned = new List<NavRecord>(ordered.Count);
        var warnings = new List<string>();
        int outliersFilled = 0;
        int consecutiveFlatDays = 0;
        int maxObservedFlatStreak = 0;

        decimal? prevCleanNav = anchorPreviousNav is > 0m ? anchorPreviousNav : null;

        for (int i = 0; i < ordered.Count; i++)
        {
            var current = ordered[i];
            if (!prevCleanNav.HasValue)
            {
                cleaned.Add(current);
                prevCleanNav = current.Nav;
                continue;
            }

            var deltaRatio = Math.Abs((current.Nav - prevCleanNav.Value) / prevCleanNav.Value);
            if (deltaRatio > maxDailyMoveRatio)
            {
                outliersFilled++;
                warnings.Add(
                    $"[{fundCode}] NAV Outlier on {current.Date:yyyy-MM-dd}: {current.Nav:N4} jumped {deltaRatio * 100m:0.00}% from {prevCleanNav.Value:N4} (> {maxDailyMoveRatio * 100m:0}%). Forward-filled with {prevCleanNav.Value:N4}.");
                var filled = NavRecord.Create(fundCode, current.Date, prevCleanNav.Value);
                cleaned.Add(filled);
            }
            else
            {
                if (current.Nav == prevCleanNav.Value)
                {
                    consecutiveFlatDays++;
                    if (consecutiveFlatDays > maxObservedFlatStreak)
                    {
                        maxObservedFlatStreak = consecutiveFlatDays;
                    }
                }
                else
                {
                    consecutiveFlatDays = 0;
                }

                cleaned.Add(current);
                prevCleanNav = current.Nav;
            }
        }

        bool lowLiquidity = maxObservedFlatStreak > MaxAllowedConsecutiveFlatDays;
        return new SeriesValidationResult<NavRecord>(cleaned, outliersFilled, lowLiquidity, warnings);
    }
}
