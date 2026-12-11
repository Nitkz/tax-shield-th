using TaxShieldTH.Domain.Entities;

namespace TaxShieldTH.DataCollector.Indicators;

public readonly record struct RawPriceBar(DateOnly Date, decimal Close);

public static class TechnicalIndicatorCalculator
{
    public static IReadOnlyList<MarketIndicator> BuildIndicators(
        string symbol,
        IEnumerable<RawPriceBar> rawBars)
    {
        var bars = rawBars
            .Where(b => b.Close > 0m)
            .GroupBy(b => b.Date)
            .Select(g => g.Last())
            .OrderBy(b => b.Date)
            .ToList();

        if (bars.Count == 0) return [];

        var normalizedSymbol = symbol.Trim().ToUpperInvariant();
        var results = new List<MarketIndicator>(bars.Count);

        const int rsiPeriod = 14;
        decimal rollingSum20 = 0m;
        decimal rollingSum200 = 0m;
        decimal avgGain = 0m;
        decimal avgLoss = 0m;

        for (int i = 0; i < bars.Count; i++)
        {
            var close = bars[i].Close;

            rollingSum20 += close;
            if (i >= 20) rollingSum20 -= bars[i - 20].Close;
            decimal? sma20 = i >= 19 ? Math.Round(rollingSum20 / 20m, 4) : null;

            rollingSum200 += close;
            if (i >= 200) rollingSum200 -= bars[i - 200].Close;
            decimal? sma200 = i >= 199 ? Math.Round(rollingSum200 / 200m, 4) : null;

            decimal? rsi14 = null;
            if (i > 0)
            {
                var diff = close - bars[i - 1].Close;
                var gain = diff > 0m ? diff : 0m;
                var loss = diff < 0m ? -diff : 0m;

                if (i <= rsiPeriod)
                {
                    avgGain += gain / rsiPeriod;
                    avgLoss += loss / rsiPeriod;
                    if (i == rsiPeriod)
                    {
                        rsi14 = Math.Round(ComputeWilderRsi(avgGain, avgLoss), 2);
                    }
                }
                else
                {
                    avgGain = ((avgGain * (rsiPeriod - 1)) + gain) / rsiPeriod;
                    avgLoss = ((avgLoss * (rsiPeriod - 1)) + loss) / rsiPeriod;
                    rsi14 = Math.Round(ComputeWilderRsi(avgGain, avgLoss), 2);
                }
            }

            results.Add(MarketIndicator.Create(
                normalizedSymbol,
                bars[i].Date,
                Math.Round(close, 4),
                sma20,
                sma200,
                rsi14));
        }

        return results;
    }

    private static decimal ComputeWilderRsi(decimal avgGain, decimal avgLoss)
    {
        if (avgLoss == 0m) return avgGain == 0m ? 50m : 100m;
        var rs = avgGain / avgLoss;
        return 100m - (100m / (1m + rs));
    }
}
