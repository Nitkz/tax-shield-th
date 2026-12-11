using System.Globalization;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Indicators;
using TaxShieldTH.DataCollector.Validation;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.DataCollector.Market;

public sealed class MarketDataCollector : IMarketDataCollector, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly IMarketIndicatorRepository _indicatorRepository;
    private readonly IOptions<DataSourcesOptions> _options;
    private readonly ILogger<MarketDataCollector> _logger;
    private readonly DataValidationService _validator;
    private readonly TokenBucketRateLimiter _rateLimiter;

    public MarketDataCollector(
        HttpClient httpClient,
        IMarketIndicatorRepository indicatorRepository,
        IOptions<DataSourcesOptions> options,
        ILogger<MarketDataCollector> logger,
        DataValidationService? validator = null)
    {
        _httpClient = httpClient;
        _indicatorRepository = indicatorRepository;
        _options = options;
        _logger = logger;
        _validator = validator ?? new DataValidationService();

        var rps = Math.Clamp(options.Value.MarketData.MaxFreeFeedRequestsPerSecond, 1, 20);
        _rateLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = rps,
            TokensPerPeriod = rps,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 200,
            AutoReplenishment = true
        });
    }
    private static readonly string[] DefaultSymbols =
    [
        BenchmarkSymbols.Spx,
        BenchmarkSymbols.MsciWorld,
        BenchmarkSymbols.SetEsg,
        BenchmarkSymbols.UsdThb
    ];

    public async Task<IReadOnlyList<DataSyncItemResult>> SyncAllMarketsAsync(
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default)
    {
        var results = new List<DataSyncItemResult>(DefaultSymbols.Length);
        foreach (var symbol in DefaultSymbols)
        {
            var item = await SyncSymbolAsync(symbol, forceRefresh, asOfDate, ct).ConfigureAwait(false);
            results.Add(item);
        }
        return results;
    }

    public async Task<DataSyncItemResult> SyncSymbolAsync(
        string symbol,
        bool forceRefresh = false,
        DateOnly? asOfDate = null,
        CancellationToken ct = default)
    {
        var normalized = symbol.Trim().ToUpperInvariant();
        var referenceDate = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));

        if (!forceRefresh && await IsCacheFreshAsync(normalized, referenceDate, ct).ConfigureAwait(false))
        {
            return new DataSyncItemResult(
                normalized,
                Succeeded: true,
                UsedCache: true,
                RecordsUpserted: 0,
                Message: $"ใช้ข้อมูลจาก LiteDB Cache (ข้อมูลล่าสุดถึงวันทำการแล้ว)");
        }

        var cfg = _options.Value;
        var (providerName, bars, error) = normalized == BenchmarkSymbols.UsdThb
            ? await FetchUsdThbSeriesAsync(cfg, referenceDate, ct).ConfigureAwait(false)
            : await FetchIndexSeriesAsync(normalized, cfg.MarketData, ct).ConfigureAwait(false);

        if (bars.Count == 0)
        {
            var existingCount = await _indicatorRepository.CountBySymbolAsync(normalized, ct).ConfigureAwait(false);
            if (existingCount > 0)
            {
                _logger.LogWarning("Failed to fetch {Symbol} ({Error}); keeping {Count} cached bars.", normalized, error, existingCount);
                return new DataSyncItemResult(
                    normalized,
                    Succeeded: true,
                    UsedCache: true,
                    RecordsUpserted: 0,
                    Message: $"Offline / Seed Mode: ดึงออนไลน์ไม่สำเร็จ ({error}) - ใช้ข้อมูลเดิมใน LiteDB ({existingCount} วัน)");
            }

            return new DataSyncItemResult(
                normalized,
                Succeeded: false,
                UsedCache: false,
                RecordsUpserted: 0,
                Message: $"ดึงข้อมูล {normalized} ล้มเหลว: {error}");
        }

        var validation = _validator.ValidateMarketSeries(normalized, bars);
        foreach (var warn in validation.Warnings)
        {
            _logger.LogWarning("{ValidationWarning}", warn);
        }

        var indicators = TechnicalIndicatorCalculator.BuildIndicators(normalized, validation.CleanedSeries);
        var upserted = await _indicatorRepository.UpsertBulkAsync(indicators, ct).ConfigureAwait(false);
        var latest = indicators[^1];
        var filterTag = validation.OutliersForwardFilled > 0
            ? $" [กรอง Outlier {validation.OutliersForwardFilled} จุด]"
            : string.Empty;

        return new DataSyncItemResult(
            normalized,
            Succeeded: true,
            UsedCache: false,
            RecordsUpserted: upserted,
            Message: $"ซิงก์จาก {providerName} สำเร็จ ({upserted} วัน, ล่าสุด {latest.Date:yyyy-MM-dd}: {latest.Close:N4}){filterTag}");
    }

    private async Task<bool> IsCacheFreshAsync(string symbol, DateOnly referenceDate, CancellationToken ct)
    {
        var count = await _indicatorRepository.CountBySymbolAsync(symbol, ct).ConfigureAwait(false);
        if (count < 200) return false;

        var latestDate = await _indicatorRepository.GetLatestDateAsync(symbol, ct).ConfigureAwait(false);
        if (!latestDate.HasValue) return false;

        var expectedLatestTradingDay = GetLatestExpectedCompletedTradingDay(referenceDate);
        return latestDate.Value >= expectedLatestTradingDay;
    }

    private static DateOnly GetLatestExpectedCompletedTradingDay(DateOnly asOfDate)
    {
        // On a weekday daytime before US/EU markets close, T-1 weekday is the guaranteed completed daily bar
        var candidate = asOfDate.AddDays(-1);
        while (candidate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            candidate = candidate.AddDays(-1);
        }
        return candidate;
    }

    private async Task<(string Provider, List<RawPriceBar> Bars, string? Error)> FetchIndexSeriesAsync(
        string symbol,
        MarketDataOptions marketOpts,
        CancellationToken ct)
    {
        if (!marketOpts.Symbols.TryGetValue(symbol, out var mapping))
        {
            return ("None", [], $"ไม่พบการตั้งค่า Ticker สำหรับ {symbol}");
        }

        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(mapping.Yahoo))
        {
            var (bars, err) = await TryFetchYahooChartAsync(marketOpts.YahooChartBaseUrl, mapping.Yahoo, ct).ConfigureAwait(false);
            if (bars.Count > 0) return ($"Yahoo ({mapping.Yahoo})", bars, null);
            if (err is not null) errors.Add($"Yahoo({mapping.Yahoo}): {err}");
        }

        if (!string.IsNullOrWhiteSpace(mapping.YahooBackup))
        {
            var (bars, err) = await TryFetchYahooChartAsync(marketOpts.YahooChartBaseUrl, mapping.YahooBackup, ct).ConfigureAwait(false);
            if (bars.Count > 0) return ($"YahooBackup ({mapping.YahooBackup})", bars, null);
            if (err is not null) errors.Add($"YahooBackup({mapping.YahooBackup}): {err}");
        }

        if (!string.IsNullOrWhiteSpace(mapping.Stooq))
        {
            var (bars, err) = await TryFetchStooqCsvAsync(marketOpts.StooqCsvBaseUrl, mapping.Stooq, ct).ConfigureAwait(false);
            if (bars.Count > 0) return ($"Stooq ({mapping.Stooq})", bars, null);
            if (err is not null) errors.Add($"Stooq({mapping.Stooq}): {err}");
        }

        return ("None", [], string.Join(" | ", errors));
    }

    private async Task<(string Provider, List<RawPriceBar> Bars, string? Error)> FetchUsdThbSeriesAsync(
        DataSourcesOptions cfg,
        DateOnly referenceDate,
        CancellationToken ct)
    {
        var errors = new List<string>();
        var bars = new List<RawPriceBar>();
        var provider = "None";

        var (ecbBars, ecbErr) = await TryFetchFrankfurterUsdThbAsync(cfg.MarketData.FrankfurterBaseUrl, referenceDate, ct).ConfigureAwait(false);
        if (ecbBars.Count >= 200)
        {
            bars = ecbBars;
            provider = "Frankfurter (ECB)";
        }
        else
        {
            if (ecbErr is not null) errors.Add($"Frankfurter: {ecbErr}");
            var (fbProvider, fbBars, fbErr) = await FetchIndexSeriesAsync(BenchmarkSymbols.UsdThb, cfg.MarketData, ct).ConfigureAwait(false);
            if (fbBars.Count > 0)
            {
                bars = fbBars;
                provider = fbProvider;
            }
            else if (ecbBars.Count > 0)
            {
                bars = ecbBars;
                provider = "Frankfurter (Partial)";
            }
            else if (fbErr is not null)
            {
                errors.Add(fbErr);
            }
        }

        if (bars.Count > 0 && !string.IsNullOrWhiteSpace(cfg.BotApi.ApiKey))
        {
            var botBar = await TryFetchBotLatestReferenceRateAsync(cfg.BotApi, referenceDate, ct).ConfigureAwait(false);
            if (botBar.HasValue)
            {
                bars.Add(botBar.Value);
                provider += " + BOT";
            }
        }

        return bars.Count > 0
            ? (provider, bars, null)
            : ("None", [], string.Join(" | ", errors));
    }

    private async Task<(List<RawPriceBar> Bars, string? Error)> TryFetchYahooChartAsync(
        string baseUrl,
        string ticker,
        CancellationToken ct)
    {
        try
        {
            using var lease = await _rateLimiter.AcquireAsync(1, ct).ConfigureAwait(false);
            var url = $"{baseUrl.TrimEnd('/')}/{Uri.EscapeDataString(ticker)}?interval=1d&range=2y";
            using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return ([], $"HTTP {(int)resp.StatusCode}");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var bars = ParseYahooChartJson(json);
            return bars.Count > 0 ? (bars, null) : ([], "Empty series");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ([], ex.Message);
        }
    }

    private async Task<(List<RawPriceBar> Bars, string? Error)> TryFetchStooqCsvAsync(
        string baseUrl,
        string ticker,
        CancellationToken ct)
    {
        try
        {
            using var lease = await _rateLimiter.AcquireAsync(1, ct).ConfigureAwait(false);
            var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            var url = $"{baseUrl}{separator}s={Uri.EscapeDataString(ticker)}&i=d";
            using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return ([], $"HTTP {(int)resp.StatusCode}");
            }

            var csv = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var bars = ParseStooqCsv(csv);
            return bars.Count > 0 ? (bars, null) : ([], "Empty CSV");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ([], ex.Message);
        }
    }

    private async Task<(List<RawPriceBar> Bars, string? Error)> TryFetchFrankfurterUsdThbAsync(
        string baseUrl,
        DateOnly referenceDate,
        CancellationToken ct)
    {
        try
        {
            using var lease = await _rateLimiter.AcquireAsync(1, ct).ConfigureAwait(false);
            var start = referenceDate.AddDays(-450).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var url = $"{baseUrl.TrimEnd('/')}/{start}..?base=USD&symbols=THB";
            using var resp = await _httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return ([], $"HTTP {(int)resp.StatusCode}");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var bars = ParseFrankfurterJson(json);
            return bars.Count > 0 ? (bars, null) : ([], "Empty rates");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ([], ex.Message);
        }
    }

    private async Task<RawPriceBar?> TryFetchBotLatestReferenceRateAsync(
        BotApiOptions botOpts,
        DateOnly referenceDate,
        CancellationToken ct)
    {
        try
        {
            var start = referenceDate.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var end = referenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var url = $"{botOpts.BaseUrl.TrimEnd('/')}/Stat-ReferenceRate/v2/DAILY_REF_RATE/?start_period={start}&end_period={end}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Authorization", botOpts.ApiKey);

            using var resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var resultEl) ||
                !resultEl.TryGetProperty("data", out var dataEl) ||
                !dataEl.TryGetProperty("data_detail", out var detailArr) ||
                detailArr.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            RawPriceBar? latest = null;
            foreach (var item in detailArr.EnumerateArray())
            {
                var periodStr = item.TryGetProperty("period", out var p) ? p.GetString() : null;
                var rateStr = item.TryGetProperty("rate", out var r) ? r.GetString() : null;
                if (DateOnly.TryParseExact(periodStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) &&
                    decimal.TryParse(rateStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate) &&
                    rate > 0m)
                {
                    if (!latest.HasValue || dt >= latest.Value.Date)
                    {
                        latest = new RawPriceBar(dt, rate);
                    }
                }
            }
            return latest;
        }
        catch
        {
            return null;
        }
    }

    public static List<RawPriceBar> ParseYahooChartJson(string json)
    {
        var list = new List<RawPriceBar>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("chart", out var chart) ||
            !chart.TryGetProperty("result", out var resultArr) ||
            resultArr.ValueKind != JsonValueKind.Array ||
            resultArr.GetArrayLength() == 0)
        {
            return list;
        }

        var res = resultArr[0];
        if (!res.TryGetProperty("timestamp", out var timestamps) ||
            !res.TryGetProperty("indicators", out var indicators) ||
            !indicators.TryGetProperty("quote", out var quotes) ||
            quotes.GetArrayLength() == 0 ||
            !quotes[0].TryGetProperty("close", out var closes))
        {
            return list;
        }

        var len = Math.Min(timestamps.GetArrayLength(), closes.GetArrayLength());
        for (int i = 0; i < len; i++)
        {
            if (closes[i].ValueKind != JsonValueKind.Number) continue;
            var closeVal = closes[i].GetDecimal();
            if (closeVal <= 0m) continue;

            var dt = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(timestamps[i].GetInt64()).UtcDateTime);
            list.Add(new RawPriceBar(dt, closeVal));
        }

        return list;
    }

    public static List<RawPriceBar> ParseStooqCsv(string csv)
    {
        var list = new List<RawPriceBar>();
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split(',');
            if (parts.Length < 5) continue;
            if (DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) &&
                decimal.TryParse(parts[4], NumberStyles.Any, CultureInfo.InvariantCulture, out var close) &&
                close > 0m)
            {
                list.Add(new RawPriceBar(dt, close));
            }
        }
        return list.OrderBy(x => x.Date).TakeLast(550).ToList();
    }

    public static List<RawPriceBar> ParseFrankfurterJson(string json)
    {
        var list = new List<RawPriceBar>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("rates", out var rates) ||
            rates.ValueKind != JsonValueKind.Object)
        {
            return list;
        }

        foreach (var dayProp in rates.EnumerateObject())
        {
            if (DateOnly.TryParseExact(dayProp.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) &&
                dayProp.Value.TryGetProperty("THB", out var thbEl) &&
                thbEl.ValueKind == JsonValueKind.Number)
            {
                var rate = thbEl.GetDecimal();
                if (rate > 0m) list.Add(new RawPriceBar(dt, rate));
            }
        }

        return list;
    }

    public void Dispose()
    {
        _rateLimiter.Dispose();
    }
}
