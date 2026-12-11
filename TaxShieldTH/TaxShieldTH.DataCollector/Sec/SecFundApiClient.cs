using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Validation;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.DataCollector.Sec;

public sealed class SecFundApiClient : ISecFundApiClient, IDisposable
{
    public const string SubscriptionHeaderName = "Ocp-Apim-Subscription-Key";

    private readonly HttpClient _httpClient;
    private readonly IFundMasterRepository _fundRepository;
    private readonly INavRecordRepository _navRepository;
    private readonly IOptions<DataSourcesOptions> _options;
    private readonly ILogger<SecFundApiClient> _logger;
    private readonly DataValidationService _validator;
    private readonly TokenBucketRateLimiter _rateLimiter;

    public SecFundApiClient(
        HttpClient httpClient,
        IFundMasterRepository fundRepository,
        INavRecordRepository navRepository,
        IOptions<DataSourcesOptions> options,
        ILogger<SecFundApiClient> logger,
        DataValidationService? validator = null)
    {
        _httpClient = httpClient;
        _fundRepository = fundRepository;
        _navRepository = navRepository;
        _options = options;
        _logger = logger;
        _validator = validator ?? new DataValidationService();

        var rps = Math.Clamp(options.Value.SecApi.MaxRequestsPerSecond, 1, 20);
        _rateLimiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = rps,
            TokensPerPeriod = rps,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 1000,
            AutoReplenishment = true
        });
    }

    public bool IsFactsheetConfigured =>
        !string.IsNullOrWhiteSpace(_options.Value.SecApi.FactsheetSubscriptionKey);

    public bool IsDailyInfoConfigured =>
        !string.IsNullOrWhiteSpace(_options.Value.SecApi.DailyInfoSubscriptionKey);

    public async Task<FundMaster?> SyncFundMetadataAsync(FundMaster fund, CancellationToken ct = default)
    {
        if (!IsFactsheetConfigured || string.IsNullOrWhiteSpace(fund.SecProjId))
        {
            return null;
        }

        var secOpts = _options.Value.SecApi;
        var baseUrl = secOpts.BaseUrl.TrimEnd('/');
        var key = secOpts.FactsheetSubscriptionKey;
        var projId = Uri.EscapeDataString(fund.SecProjId.Trim());

        var riskLevel = await FetchRiskLevelAsync($"{baseUrl}/FundFactsheet/fund/{projId}/suitability", key, ct).ConfigureAwait(false);
        var terPct = await FetchActualTerPctAsync($"{baseUrl}/FundFactsheet/fund/{projId}/fee", key, ct).ConfigureAwait(false);
        var fxPolicy = await FetchFxPolicyAsync($"{baseUrl}/FundFactsheet/fund/{projId}/policy", key, fund.FxPolicy, ct).ConfigureAwait(false);

        // Preserve local MasterFundTerPct, BenchmarkSymbol, HolidayCountries, and LastTaxOrderDateOverride
        var updated = fund with
        {
            RiskLevel = riskLevel ?? fund.RiskLevel,
            TerPct = terPct ?? fund.TerPct,
            FxPolicy = fxPolicy
        };

        await _fundRepository.UpsertAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<DataSyncItemResult> SyncIncrementalNavAsync(
        FundMaster fund,
        DateOnly? asOfDate = null,
        CancellationToken ct = default)
    {
        if (!IsDailyInfoConfigured)
        {
            return new DataSyncItemResult(
                $"SEC_NAV:{fund.FundCode}",
                Succeeded: true,
                UsedCache: true,
                RecordsUpserted: 0,
                Message: "ไม่ได้ตั้งค่า SEC DailyInfo Key - ใช้ข้อมูล NAV ใน LiteDB / CSV");
        }

        if (string.IsNullOrWhiteSpace(fund.SecProjId))
        {
            return new DataSyncItemResult(
                $"SEC_NAV:{fund.FundCode}",
                Succeeded: false,
                UsedCache: true,
                RecordsUpserted: 0,
                Message: $"กองทุน {fund.FundCode} ไม่มีรหัส SecProjId");
        }

        var secOpts = _options.Value.SecApi;
        var targetEnd = asOfDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var latestInDb = await _navRepository.GetLatestDateAsync(fund.FundCode, ct).ConfigureAwait(false);

        var maxBackDays = Math.Max(5, secOpts.MaxIncrementalDaysPerSync);
        var earliestAllowed = targetEnd.AddDays(-maxBackDays);
        var startDate = latestInDb.HasValue
            ? latestInDb.Value.AddDays(1)
            : earliestAllowed;

        if (startDate < earliestAllowed)
        {
            startDate = earliestAllowed;
        }

        if (startDate > targetEnd)
        {
            return new DataSyncItemResult(
                $"SEC_NAV:{fund.FundCode}",
                Succeeded: true,
                UsedCache: true,
                RecordsUpserted: 0,
                Message: $"ข้อมูล NAV ล่าสุดแล้ว ({latestInDb:yyyy-MM-dd})");
        }

        var baseUrl = secOpts.BaseUrl.TrimEnd('/');
        var key = secOpts.DailyInfoSubscriptionKey;
        var projId = Uri.EscapeDataString(fund.SecProjId.Trim());
        var fetchedRecords = new List<NavRecord>();

        for (var date = startDate; date <= targetEnd; date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            var dateIso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var url = $"{baseUrl}/FundDailyInfo/{projId}/dailynav/{dateIso}";

            using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
            if (resp is null || resp.StatusCode == HttpStatusCode.NoContent)
            {
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("SEC DailyNAV HTTP {Status} for {Fund} on {Date}", (int)resp.StatusCode, fund.FundCode, dateIso);
                continue;
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var navVal = TryParseSecDailyNav(json);
            if (navVal.HasValue && navVal.Value > 0m)
            {
                fetchedRecords.Add(NavRecord.Create(fund.FundCode, date, navVal.Value));
            }
        }

        int upserted = 0;
        if (fetchedRecords.Count > 0)
        {
            var prevRecord = await _navRepository.GetLatestAsync(fund.FundCode, ct).ConfigureAwait(false);
            var validation = _validator.ValidateNavSeries(fund.FundCode, fetchedRecords, prevRecord?.Nav);
            foreach (var w in validation.Warnings)
            {
                _logger.LogWarning("{SecNavValidation}", w);
            }
            upserted = await _navRepository.UpsertBulkAsync(validation.CleanedSeries, ct).ConfigureAwait(false);
        }

        return new DataSyncItemResult(
            $"SEC_NAV:{fund.FundCode}",
            Succeeded: true,
            UsedCache: upserted == 0,
            RecordsUpserted: upserted,
            Message: upserted > 0
                ? $"อัปเดต NAV จาก ก.ล.ต. เพิ่ม {upserted} วันทำการ"
                : "ไม่มีวันทำการใหม่เพิ่มเติมจาก ก.ล.ต.");
    }

    private async Task<int?> FetchRiskLevelAsync(string url, string key, CancellationToken ct)
    {
        using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent) return null;

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var elem = UnwrapFirstElement(doc.RootElement);
        if (elem.ValueKind != JsonValueKind.Object) return null;

        if (elem.TryGetProperty("risk_spectrum", out var rs))
        {
            if (rs.ValueKind == JsonValueKind.Number && rs.TryGetInt32(out var n) && n is >= 1 and <= 8)
                return n;

            if (rs.ValueKind == JsonValueKind.String)
            {
                var digits = new string((rs.GetString() ?? string.Empty).Where(char.IsDigit).ToArray());
                if (int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed is >= 1 and <= 8)
                    return parsed;
            }
        }
        return null;
    }

    private async Task<decimal?> FetchActualTerPctAsync(string url, string key, CancellationToken ct)
    {
        using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent) return null;

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        decimal totalMgmtAndExpense = 0m;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var desc = item.TryGetProperty("fee_type_desc", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
            var actualVal = TryReadDecimal(item, "actual_value");
            if (!actualVal.HasValue || actualVal.Value <= 0m) continue;

            if (desc.Contains("รวมค่าใช้จ่าย", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Total Expense", StringComparison.OrdinalIgnoreCase))
            {
                return actualVal.Value;
            }

            if (desc.Contains("การจัดการ", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("ผู้ดูแลผลประโยชน์", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("นายทะเบียน", StringComparison.OrdinalIgnoreCase))
            {
                totalMgmtAndExpense += actualVal.Value;
            }
        }

        return totalMgmtAndExpense > 0m ? Math.Round(totalMgmtAndExpense, 4) : null;
    }

    private async Task<FxPolicyType> FetchFxPolicyAsync(string url, string key, FxPolicyType fallback, CancellationToken ct)
    {
        using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent) return fallback;

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (json.Contains("ไม่ป้องกัน", StringComparison.OrdinalIgnoreCase) ||
            json.Contains("Unhedged", StringComparison.OrdinalIgnoreCase))
        {
            return FxPolicyType.Unhedged;
        }

        if (json.Contains("ดุลยพินิจ", StringComparison.OrdinalIgnoreCase) ||
            json.Contains("Dynamic", StringComparison.OrdinalIgnoreCase))
        {
            return FxPolicyType.Dynamic;
        }

        if (json.Contains("ทั้งหมด", StringComparison.OrdinalIgnoreCase) ||
            json.Contains("เกือบทั้งหมด", StringComparison.OrdinalIgnoreCase) ||
            json.Contains("Hedged", StringComparison.OrdinalIgnoreCase))
        {
            return FxPolicyType.Hedged;
        }

        return fallback;
    }

    private async Task<HttpResponseMessage?> SendThrottledGetAsync(string url, string subscriptionKey, CancellationToken ct)
    {
        using var lease = await _rateLimiter.AcquireAsync(1, ct).ConfigureAwait(false);
        if (!lease.IsAcquired) return null;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation(SubscriptionHeaderName, subscriptionKey);
            return await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "SEC API request error on {Url}", url);
            return null;
        }
    }

    public static decimal? TryParseSecDailyNav(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var elem = UnwrapFirstElement(doc.RootElement);
        if (elem.ValueKind != JsonValueKind.Object) return null;

        return TryReadDecimal(elem, "last_val") ?? TryReadDecimal(elem, "nav");
    }

    private static JsonElement UnwrapFirstElement(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;

    private static decimal? TryReadDecimal(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var d)) return d;
        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return null;
    }

    public void Dispose()
    {
        _rateLimiter.Dispose();
    }
}
