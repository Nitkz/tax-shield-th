using System.Diagnostics;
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
    private const int MinRequestIntervalMs = 16;
    private const int MaxRateLimitRetries = 3;

    private readonly HttpClient _httpClient;
    private readonly IFundMasterRepository _fundRepository;
    private readonly INavRecordRepository _navRepository;
    private readonly ITaxFundCatalogRepository? _catalogRepository;
    private readonly IOptions<DataSourcesOptions> _options;
    private readonly ILogger<SecFundApiClient> _logger;
    private readonly DataValidationService _validator;
    private readonly TokenBucketRateLimiter _rateLimiter;
    private readonly SemaphoreSlim _pacingLock = new(1, 1);
    private long _lastRequestTimestamp;

    public SecFundApiClient(
        HttpClient httpClient,
        IFundMasterRepository fundRepository,
        INavRecordRepository navRepository,
        IOptions<DataSourcesOptions> options,
        ILogger<SecFundApiClient> logger,
        DataValidationService? validator = null,
        ITaxFundCatalogRepository? catalogRepository = null)
    {
        _httpClient = httpClient;
        _fundRepository = fundRepository;
        _navRepository = navRepository;
        _catalogRepository = catalogRepository;
        _options = options;
        _logger = logger;
        _validator = validator ?? new DataValidationService();

        // SEC Open API allows up to 5,000 requests / 300 seconds (~16.67 req/s)
        var rps = Math.Clamp(options.Value.SecApi.MaxRequestsPerSecond, 1, 16);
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

        var riskLevel = await FetchRiskLevelAsync(baseUrl, projId, key, ct).ConfigureAwait(false);
        var (terPct, frontEndFeePct, switchingOutFeePct) = await FetchFeeBreakdownAsync(baseUrl, projId, key, ct).ConfigureAwait(false);
        var fxPolicy = await FetchFxPolicyAsync(baseUrl, projId, key, fund.FxPolicy, ct).ConfigureAwait(false);

        // Preserve local MasterFundTerPct, BenchmarkSymbol, HolidayCountries, and LastTaxOrderDateOverride
        var updated = fund with
        {
            RiskLevel = riskLevel ?? fund.RiskLevel,
            TerPct = terPct ?? fund.TerPct,
            FrontEndFeeActualPct = frontEndFeePct ?? fund.FrontEndFeeActualPct,
            SwitchingOutFeeActualPct = switchingOutFeePct ?? fund.SwitchingOutFeeActualPct,
            FxPolicy = fxPolicy
        };

        await _fundRepository.UpsertAsync(updated, ct).ConfigureAwait(false);
        return updated;
    }

    public Task<DataSyncItemResult> SyncAllThaiTaxFundsCatalogAsync(CancellationToken ct = default) =>
        SyncAllThaiTaxFundsCatalogAsync(progress: null, ct);

    public async Task<DataSyncItemResult> SyncAllThaiTaxFundsCatalogAsync(
        IProgress<CatalogSyncProgress>? progress,
        CancellationToken ct = default)
    {
        if (_catalogRepository is null)
        {
            return new DataSyncItemResult(
                "SEC_CATALOG",
                Succeeded: false,
                UsedCache: false,
                RecordsUpserted: 0,
                Message: "Catalog repository is not configured.");
        }

        if (!IsFactsheetConfigured)
        {
            return new DataSyncItemResult(
                "SEC_CATALOG",
                Succeeded: false,
                UsedCache: false,
                RecordsUpserted: 0,
                Message: $"ยังไม่ได้ตั้งค่า SEC Factsheet Subscription Key — สมัครฟรีได้ที่ {_options.Value.SecApi.PortalUrl}");
        }

        var secOpts = _options.Value.SecApi;
        var baseUrl = secOpts.BaseUrl.TrimEnd('/');
        var key = secOpts.FactsheetSubscriptionKey;

        var existingByProjId = (await _catalogRepository.GetAllAsync(ct).ConfigureAwait(false))
            .ToDictionary(x => x.ProjId, StringComparer.OrdinalIgnoreCase);

        var discovered = new Dictionary<string, TaxFundCatalogItem>(StringComparer.OrdinalIgnoreCase);

        // Try SEC Open Data v2 first (secopendata.sec.or.th keys use /v2/fund/general-info/profiles)
        var (v2Supported, v2AmcCount, v2ProfilesScanned, v2ErrorResult) = await TrySyncCatalogV2Async(
            baseUrl,
            key,
            secOpts.PortalUrl,
            existingByProjId,
            discovered,
            progress,
            ct).ConfigureAwait(false);

        if (v2ErrorResult is not null)
        {
            progress?.Report(new CatalogSyncProgress(0, v2ProfilesScanned, discovered.Count, v2AmcCount, true, false, v2ErrorResult.Message));
            return v2ErrorResult;
        }

        int amcCount = v2AmcCount;
        int totalScanned = v2ProfilesScanned;
        if (!v2Supported)
        {
            using var amcResp = await SendThrottledGetAsync($"{baseUrl}/FundFactsheet/fund/amc", key, ct).ConfigureAwait(false);
            if (amcResp is null)
            {
                return new DataSyncItemResult("SEC_CATALOG", false, false, 0, "เชื่อมต่อ SEC AMC API ไม่สำเร็จ");
            }

            if (amcResp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new DataSyncItemResult(
                    "SEC_CATALOG",
                    false,
                    false,
                    0,
                    $"SEC Factsheet Key ไม่ถูกต้องหรือหมดอายุ (HTTP {(int)amcResp.StatusCode}) — ตรวจสอบได้ที่ {secOpts.PortalUrl}");
            }

            if (!amcResp.IsSuccessStatusCode)
            {
                return new DataSyncItemResult("SEC_CATALOG", false, false, 0, $"SEC AMC API HTTP {(int)amcResp.StatusCode}");
            }

            var amcJson = await amcResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var amcs = ParseAmcList(amcJson);
            if (amcs.Count == 0)
            {
                return new DataSyncItemResult("SEC_CATALOG", false, false, 0, "ไม่พบรายชื่อ บลจ. จาก SEC API");
            }

            amcCount = amcs.Count;
            int amcIdx = 0;
            foreach (var (amcId, amcName) in amcs)
            {
                amcIdx++;
                var escapedAmc = Uri.EscapeDataString(amcId);
                using var fundsResp = await SendThrottledGetAsync($"{baseUrl}/FundFactsheet/fund/amc/{escapedAmc}", key, ct).ConfigureAwait(false);
                if (fundsResp is null || !fundsResp.IsSuccessStatusCode || fundsResp.StatusCode == HttpStatusCode.NoContent)
                {
                    continue;
                }

                var fundsJson = await fundsResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(fundsJson);
                if (!TryGetItemsArray(doc.RootElement, out var items)) continue;

                totalScanned += items.GetArrayLength();
                AddCatalogItemsFromArray(items, existingByProjId, discovered, amcId, amcName);

                progress?.Report(new CatalogSyncProgress(
                    PageNumber: amcIdx,
                    TotalProfilesScanned: totalScanned,
                    TaxFundsMatched: discovered.Count,
                    AmcsDiscovered: amcIdx,
                    IsCompleted: false,
                    Succeeded: true,
                    Message: $"กำลังดึง บลจ. {amcIdx}/{amcCount} ({amcName}) — พบ {discovered.Count} กองทุนลดหย่อนภาษี"));
            }
        }

        if (discovered.Count > 0)
        {
            await _catalogRepository.UpsertManyAsync(discovered.Values, ct).ConfigureAwait(false);
        }

        var doneMsg = $"กวาดรายชื่อกองทุนลดหย่อนภาษี (Thai ESG & RMF) จาก {amcCount} บลจ. สำเร็จ {discovered.Count} กองทุน";
        progress?.Report(new CatalogSyncProgress(0, totalScanned, discovered.Count, amcCount, true, true, doneMsg));

        return new DataSyncItemResult(
            "SEC_CATALOG",
            Succeeded: true,
            UsedCache: false,
            RecordsUpserted: discovered.Count,
            Message: doneMsg);
    }

    private async Task<(bool Supported, int AmcCount, int ProfilesScanned, DataSyncItemResult? ErrorResult)> TrySyncCatalogV2Async(
        string baseUrl,
        string key,
        string portalUrl,
        IReadOnlyDictionary<string, TaxFundCatalogItem> existingByProjId,
        Dictionary<string, TaxFundCatalogItem> discovered,
        IProgress<CatalogSyncProgress>? progress,
        CancellationToken ct)
    {
        var amcIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int profilesScanned = 0;
        string? cursor = null;

        for (int page = 0; page < 150; page++)
        {
            var url = $"{baseUrl}/v2/fund/general-info/profiles?page_size=100&fund_status=Registered";
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                url += $"&next_cursor={Uri.EscapeDataString(cursor)}";
            }

            using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
            if (resp is null)
            {
                return (page > 0, amcIds.Count, profilesScanned, page > 0 ? null : new DataSyncItemResult("SEC_CATALOG", false, false, 0, "เชื่อมต่อ SEC v2 API ไม่สำเร็จ"));
            }

            if (resp.StatusCode == HttpStatusCode.NotFound && page == 0)
            {
                return (false, 0, 0, null);
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return (true, amcIds.Count, profilesScanned, new DataSyncItemResult(
                    "SEC_CATALOG",
                    false,
                    false,
                    0,
                    $"SEC Factsheet Key ไม่ถูกต้องหรือหมดอายุ (HTTP {(int)resp.StatusCode}) — ตรวจสอบได้ที่ {portalUrl}"));
            }

            if (!resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent)
            {
                break;
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!TryGetItemsArray(doc.RootElement, out var items) || items.GetArrayLength() == 0)
            {
                break;
            }

            profilesScanned += items.GetArrayLength();
            foreach (var elem in items.EnumerateArray())
            {
                var amcId = TryReadString(elem, "unique_id");
                if (!string.IsNullOrWhiteSpace(amcId))
                {
                    amcIds.Add(amcId);
                }
            }

            AddCatalogItemsFromArray(items, existingByProjId, discovered);

            progress?.Report(new CatalogSyncProgress(
                PageNumber: page + 1,
                TotalProfilesScanned: profilesScanned,
                TaxFundsMatched: discovered.Count,
                AmcsDiscovered: amcIds.Count,
                IsCompleted: false,
                Succeeded: true,
                Message: $"กำลังดึงข้อมูล ก.ล.ต. หน้าที่ {page + 1}... สแกนแล้ว {profilesScanned:N0} รายการ (พบ Thai ESG & RMF {discovered.Count:N0} กอง จาก {amcIds.Count} บลจ.)"));

            cursor = doc.RootElement.ValueKind == JsonValueKind.Object &&
                     doc.RootElement.TryGetProperty("next_cursor", out var ncProp) &&
                     ncProp.ValueKind == JsonValueKind.String
                ? ncProp.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        return (true, amcIds.Count, profilesScanned, null);
    }

    private static void AddCatalogItemsFromArray(
        JsonElement items,
        IReadOnlyDictionary<string, TaxFundCatalogItem> existingByProjId,
        Dictionary<string, TaxFundCatalogItem> discovered,
        string? fallbackAmcId = null,
        string? fallbackAmcName = null)
    {
        foreach (var elem in items.EnumerateArray())
        {
            var projId = TryReadString(elem, "proj_id");
            var abbr = TryReadString(elem, "proj_abbr_name");
            var nameTh = TryReadString(elem, "proj_name_th");
            var nameEn = TryReadString(elem, "proj_name_en");
            var status = TryReadString(elem, "fund_status");

            if (string.IsNullOrWhiteSpace(projId) || string.IsNullOrWhiteSpace(abbr))
            {
                continue;
            }

            if (!TaxFundClassifier.TryClassify(status, abbr, nameTh, nameEn, out var taxType, out var assetPolicy))
            {
                continue;
            }

            var amcId = TryReadString(elem, "unique_id");
            if (string.IsNullOrWhiteSpace(amcId)) amcId = fallbackAmcId ?? string.Empty;

            var amcName = TryReadString(elem, "comp_name_th");
            if (string.IsNullOrWhiteSpace(amcName)) amcName = TryReadString(elem, "comp_name_en");
            if (string.IsNullOrWhiteSpace(amcName)) amcName = !string.IsNullOrWhiteSpace(fallbackAmcName) ? fallbackAmcName : amcId;

            var regisDate = TryReadDateOnly(elem, "regis_date");
            existingByProjId.TryGetValue(projId, out var prev);

            discovered[projId] = new TaxFundCatalogItem
            {
                ProjId = projId,
                FundCode = abbr.ToUpperInvariant(),
                FundNameTh = nameTh,
                FundNameEn = nameEn,
                AmcUniqueId = amcId,
                AmcNameTh = amcName,
                TaxType = taxType,
                AssetPolicy = assetPolicy,
                RegisDate = regisDate,
                IsInActiveScreener = prev?.IsInActiveScreener ?? false,
                IsDeepSynced = prev?.IsDeepSynced ?? false,
                LastDeepSyncedAt = prev?.LastDeepSyncedAt
            };
        }
    }

    public async Task<FundMaster?> DeepSyncTaxFundAsync(
        string fundCodeOrProjId,
        DateOnly? asOfDate = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fundCodeOrProjId)) return null;
        var key = fundCodeOrProjId.Trim();

        TaxFundCatalogItem? catalogItem = null;
        if (_catalogRepository is not null)
        {
            catalogItem = await _catalogRepository.GetByProjIdAsync(key, ct).ConfigureAwait(false)
                ?? await _catalogRepository.GetByFundCodeAsync(key, ct).ConfigureAwait(false);
        }

        var existingFund = await _fundRepository.GetByCodeAsync(catalogItem?.FundCode ?? key, ct).ConfigureAwait(false);

        FundMaster targetFund;
        if (existingFund is not null)
        {
            targetFund = existingFund with
            {
                SecProjId = string.IsNullOrWhiteSpace(existingFund.SecProjId) ? catalogItem?.ProjId : existingFund.SecProjId,
                FundNameTh = string.IsNullOrWhiteSpace(existingFund.FundNameTh) && catalogItem is not null ? catalogItem.FundNameTh : existingFund.FundNameTh,
                AmcName = string.IsNullOrWhiteSpace(existingFund.AmcName) && catalogItem is not null ? catalogItem.AmcNameTh : existingFund.AmcName,
                TaxType = catalogItem?.TaxType ?? (existingFund.IsThaiEsg ? TaxFundType.ThaiESG : TaxFundType.RMF),
                AssetPolicy = catalogItem?.AssetPolicy ?? existingFund.AssetPolicy
            };
        }
        else if (catalogItem is not null)
        {
            targetFund = new FundMaster
            {
                FundCode = catalogItem.FundCode,
                SecProjId = catalogItem.ProjId,
                FundNameTh = string.IsNullOrWhiteSpace(catalogItem.FundNameTh) ? catalogItem.FundCode : catalogItem.FundNameTh,
                AmcName = catalogItem.AmcNameTh,
                Category = TaxFundClassifier.ToFundCategory(catalogItem.TaxType, catalogItem.AssetPolicy),
                BenchmarkSymbol = TaxFundClassifier.ToDefaultBenchmark(catalogItem.AssetPolicy),
                TaxType = catalogItem.TaxType,
                AssetPolicy = catalogItem.AssetPolicy,
                FxPolicy = catalogItem.TaxType == TaxFundType.ThaiESG ? FxPolicyType.None : FxPolicyType.Hedged,
                HolidayCountries = TaxFundClassifier.ToHolidayCountries(catalogItem.AssetPolicy)
            };
        }
        else
        {
            return null;
        }

        await _fundRepository.UpsertAsync(targetFund, ct).ConfigureAwait(false);

        var syncedFund = await SyncFundMetadataAsync(targetFund, ct).ConfigureAwait(false) ?? targetFund;
        await SyncIncrementalNavAsync(syncedFund, asOfDate, ct).ConfigureAwait(false);

        if (_catalogRepository is not null && catalogItem is not null)
        {
            await _catalogRepository.UpsertAsync(catalogItem with
            {
                IsInActiveScreener = true,
                IsDeepSynced = true,
                LastDeepSyncedAt = DateTimeOffset.UtcNow
            }, ct).ConfigureAwait(false);
        }

        return syncedFund;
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

        var (v2Supported, v2Records, authErrorResult) = await TryFetchDailyNavV2Async(
            baseUrl,
            projId,
            fund.FundCode,
            startDate,
            targetEnd,
            key,
            secOpts.PortalUrl,
            ct).ConfigureAwait(false);

        if (authErrorResult is not null)
        {
            return authErrorResult;
        }

        if (v2Supported)
        {
            fetchedRecords.AddRange(v2Records);
        }
        else
        {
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

                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    _logger.LogWarning("SEC DailyNAV authentication failed ({Status}) for {Fund}. Verify DailyInfoSubscriptionKey from {PortalUrl}", (int)resp.StatusCode, fund.FundCode, secOpts.PortalUrl);
                    return new DataSyncItemResult(
                        $"SEC_NAV:{fund.FundCode}",
                        Succeeded: false,
                        UsedCache: true,
                        RecordsUpserted: 0,
                        Message: $"SEC DailyInfo Key ไม่ถูกต้องหรือหมดอายุ (HTTP {(int)resp.StatusCode}) — ตรวจสอบ Key ได้ที่ {secOpts.PortalUrl}");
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

    private async Task<(bool Supported, List<NavRecord> Records, DataSyncItemResult? AuthError)> TryFetchDailyNavV2Async(
        string baseUrl,
        string escapedProjId,
        string fundCode,
        DateOnly startDate,
        DateOnly endDate,
        string key,
        string portalUrl,
        CancellationToken ct)
    {
        var records = new List<NavRecord>();
        var startIso = startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var endIso = endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? cursor = null;

        for (int page = 0; page < 50; page++)
        {
            var url = $"{baseUrl}/v2/fund/daily-info/nav?proj_id={escapedProjId}&start_nav_date={startIso}&end_nav_date={endIso}&page_size=100";
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                url += $"&next_cursor={Uri.EscapeDataString(cursor)}";
            }

            using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
            if (resp is null)
            {
                return (page > 0, records, null);
            }

            if (resp.StatusCode == HttpStatusCode.NotFound && page == 0)
            {
                return (false, records, null);
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("SEC DailyNAV v2 authentication failed ({Status}) for {Fund}. Verify DailyInfoSubscriptionKey from {PortalUrl}", (int)resp.StatusCode, fundCode, portalUrl);
                return (true, records, new DataSyncItemResult(
                    $"SEC_NAV:{fundCode}",
                    Succeeded: false,
                    UsedCache: true,
                    RecordsUpserted: 0,
                    Message: $"SEC DailyInfo Key ไม่ถูกต้องหรือหมดอายุ (HTTP {(int)resp.StatusCode}) — ตรวจสอบ Key ได้ที่ {portalUrl}"));
            }

            if (resp.StatusCode == HttpStatusCode.NoContent)
            {
                break;
            }

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("SEC DailyNAV v2 HTTP {Status} for {Fund}", (int)resp.StatusCode, fundCode);
                break;
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (TryGetItemsArray(doc.RootElement, out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("nav_date", out var dProp) ||
                        !DateOnly.TryParseExact(dProp.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var navDate))
                    {
                        continue;
                    }

                    var navVal = TryReadDecimal(item, "last_val") ?? TryReadDecimal(item, "nav");
                    if (navVal.HasValue && navVal.Value > 0m)
                    {
                        records.Add(NavRecord.Create(fundCode, navDate, navVal.Value));
                    }
                }
            }

            cursor = doc.RootElement.ValueKind == JsonValueKind.Object &&
                     doc.RootElement.TryGetProperty("next_cursor", out var nc) &&
                     nc.ValueKind == JsonValueKind.String
                ? nc.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        return (true, records, null);
    }

    private async Task<int?> FetchRiskLevelAsync(string baseUrl, string escapedProjId, string key, CancellationToken ct)
    {
        var v2Url = $"{baseUrl}/v2/fund/factsheet/risk-spectrum?proj_id={escapedProjId}&latest=true";
        using var v2Resp = await SendThrottledGetAsync(v2Url, key, ct).ConfigureAwait(false);
        var resp = v2Resp;
        if (resp is null || resp.StatusCode == HttpStatusCode.NotFound)
        {
            v2Resp?.Dispose();
            resp = await SendThrottledGetAsync($"{baseUrl}/FundFactsheet/fund/{escapedProjId}/suitability", key, ct).ConfigureAwait(false);
        }

        using (resp)
        {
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
    }

    private async Task<(decimal? TerPct, decimal? FrontEndFeePct, decimal? SwitchingOutFeePct)> FetchFeeBreakdownAsync(
        string baseUrl,
        string escapedProjId,
        string key,
        CancellationToken ct)
    {
        var v2Url = $"{baseUrl}/v2/fund/factsheet/fees?proj_id={escapedProjId}&latest=true";
        using var v2Resp = await SendThrottledGetAsync(v2Url, key, ct).ConfigureAwait(false);
        var resp = v2Resp;
        if (resp is null || resp.StatusCode == HttpStatusCode.NotFound)
        {
            v2Resp?.Dispose();
            resp = await SendThrottledGetAsync($"{baseUrl}/FundFactsheet/fund/{escapedProjId}/fee", key, ct).ConfigureAwait(false);
        }

        using (resp)
        {
            if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent)
                return (null, null, null);

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!TryGetItemsArray(doc.RootElement, out var items)) return (null, null, null);

            decimal? explicitTer = null;
            decimal totalMgmtAndExpense = 0m;
            decimal? frontEndFee = null;
            decimal? switchingOutFee = null;

            foreach (var item in items.EnumerateArray())
            {
                var desc = item.TryGetProperty("fee_type_desc", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
                var actualVal = TryReadDecimal(item, "actual_value") ?? TryReadDecimal(item, "rate");
                if (!actualVal.HasValue || actualVal.Value < 0m) continue;

                if (desc.Contains("รวมค่าใช้จ่าย", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Total Expense", StringComparison.OrdinalIgnoreCase))
                {
                    if (actualVal.Value > 0m) explicitTer = actualVal.Value;
                }
                else if (desc.Contains("การขาย", StringComparison.OrdinalIgnoreCase) ||
                         desc.Contains("Front-end", StringComparison.OrdinalIgnoreCase))
                {
                    frontEndFee = actualVal.Value;
                }
                else if (desc.Contains("สับเปลี่ยน", StringComparison.OrdinalIgnoreCase) ||
                         desc.Contains("Switching", StringComparison.OrdinalIgnoreCase))
                {
                    if (desc.Contains("ออก", StringComparison.OrdinalIgnoreCase) || !switchingOutFee.HasValue)
                    {
                        switchingOutFee = actualVal.Value;
                    }
                }
                else if (desc.Contains("การจัดการ", StringComparison.OrdinalIgnoreCase) ||
                         desc.Contains("ผู้ดูแลผลประโยชน์", StringComparison.OrdinalIgnoreCase) ||
                         desc.Contains("นายทะเบียน", StringComparison.OrdinalIgnoreCase))
                {
                    if (actualVal.Value > 0m) totalMgmtAndExpense += actualVal.Value;
                }
            }

            var resolvedTer = explicitTer ?? (totalMgmtAndExpense > 0m ? Math.Round(totalMgmtAndExpense, 4) : null);
            return (resolvedTer, frontEndFee, switchingOutFee);
        }
    }

    private async Task<FxPolicyType> FetchFxPolicyAsync(string baseUrl, string escapedProjId, string key, FxPolicyType fallback, CancellationToken ct)
    {
        var v2Url = $"{baseUrl}/v2/fund/general-info/profiles?proj_id={escapedProjId}";
        using var v2Resp = await SendThrottledGetAsync(v2Url, key, ct).ConfigureAwait(false);
        var resp = v2Resp;
        if (resp is null || resp.StatusCode == HttpStatusCode.NotFound)
        {
            v2Resp?.Dispose();
            resp = await SendThrottledGetAsync($"{baseUrl}/FundFactsheet/fund/{escapedProjId}/policy", key, ct).ConfigureAwait(false);
        }

        using (resp)
        {
            if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent) return fallback;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var textToInspect = json;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var elem = UnwrapFirstElement(doc.RootElement);
                if (elem.ValueKind == JsonValueKind.Object &&
                    elem.TryGetProperty("exchange_rate_protection_policy", out var fxProp) &&
                    fxProp.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(fxProp.GetString()))
                {
                    textToInspect = fxProp.GetString()!;
                }
            }
            catch (JsonException)
            {
                // Fallback to raw JSON substring check
            }

            if (textToInspect.Contains("ไม่ป้องกัน", StringComparison.OrdinalIgnoreCase) ||
                textToInspect.Contains("Unhedged", StringComparison.OrdinalIgnoreCase))
            {
                return FxPolicyType.Unhedged;
            }

            if (textToInspect.Contains("ดุลยพินิจ", StringComparison.OrdinalIgnoreCase) ||
                textToInspect.Contains("Dynamic", StringComparison.OrdinalIgnoreCase))
            {
                return FxPolicyType.Dynamic;
            }

            if (textToInspect.Contains("ทั้งหมด", StringComparison.OrdinalIgnoreCase) ||
                textToInspect.Contains("เกือบทั้งหมด", StringComparison.OrdinalIgnoreCase) ||
                textToInspect.Contains("Hedged", StringComparison.OrdinalIgnoreCase))
            {
                return FxPolicyType.Hedged;
            }

            return fallback;
        }
    }

    private async Task<HttpResponseMessage?> SendThrottledGetAsync(string url, string subscriptionKey, CancellationToken ct)
    {
        for (int attempt = 0; attempt <= MaxRateLimitRetries; attempt++)
        {
            using var lease = await _rateLimiter.AcquireAsync(1, ct).ConfigureAwait(false);
            if (!lease.IsAcquired) return null;

            await EnforceMinimumIntervalAsync(ct).ConfigureAwait(false);

            HttpResponseMessage resp;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation(SubscriptionHeaderName, subscriptionKey);
                resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "SEC API request error on {Url}", url);
                return null;
            }
            finally
            {
                Volatile.Write(ref _lastRequestTimestamp, Stopwatch.GetTimestamp());
            }

            if ((int)resp.StatusCode is 421 or 429 && attempt < MaxRateLimitRetries)
            {
                var delay = GetRetryAfterDelay(resp);
                _logger.LogWarning(
                    "SEC API returned HTTP {Status} on {Url}; waiting {DelayMs}ms before retry {Attempt}/{Max}",
                    (int)resp.StatusCode,
                    url,
                    (int)delay.TotalMilliseconds,
                    attempt + 1,
                    MaxRateLimitRetries);
                resp.Dispose();
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }

            return resp;
        }

        return null;
    }

    private async Task EnforceMinimumIntervalAsync(CancellationToken ct)
    {
        await _pacingLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var last = Volatile.Read(ref _lastRequestTimestamp);
            if (last > 0)
            {
                var elapsedMs = Stopwatch.GetElapsedTime(last).TotalMilliseconds;
                var remainingMs = MinRequestIntervalMs - elapsedMs;
                if (remainingMs > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remainingMs)), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _pacingLock.Release();
        }
    }

    private static TimeSpan GetRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? candidate = retryAfter?.Delta;
        if (candidate is null && retryAfter?.Date is DateTimeOffset date)
        {
            candidate = date - DateTimeOffset.UtcNow;
        }

        var delay = candidate ?? TimeSpan.FromSeconds(2);
        if (delay < TimeSpan.FromMilliseconds(MinRequestIntervalMs))
        {
            return TimeSpan.FromMilliseconds(MinRequestIntervalMs);
        }

        return delay > TimeSpan.FromSeconds(60) ? TimeSpan.FromSeconds(60) : delay;
    }

    public static decimal? TryParseSecDailyNav(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var elem = UnwrapFirstElement(doc.RootElement);
        if (elem.ValueKind != JsonValueKind.Object) return null;

        return TryReadDecimal(elem, "last_val") ?? TryReadDecimal(elem, "nav");
    }

    private static bool TryGetItemsArray(JsonElement root, out JsonElement items)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("items", out var prop) &&
            prop.ValueKind == JsonValueKind.Array)
        {
            items = prop;
            return true;
        }

        if (root.ValueKind == JsonValueKind.Array)
        {
            items = root;
            return true;
        }

        items = default;
        return false;
    }

    private static JsonElement UnwrapFirstElement(JsonElement root)
    {
        if (TryGetItemsArray(root, out var items) && items.GetArrayLength() > 0)
        {
            return items[0];
        }

        return root;
    }

    private static List<(string UniqueId, string NameTh)> ParseAmcList(string json)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var doc = JsonDocument.Parse(json);
        if (!TryGetItemsArray(doc.RootElement, out var items)) return result;

        foreach (var elem in items.EnumerateArray())
        {
            var id = TryReadString(elem, "unique_id");
            if (string.IsNullOrWhiteSpace(id)) continue;

            var nameTh = TryReadString(elem, "name_th");
            if (string.IsNullOrWhiteSpace(nameTh))
            {
                nameTh = TryReadString(elem, "name_en");
            }
            result.Add((id, nameTh));
        }

        return result;
    }

    private static string TryReadString(JsonElement obj, string propName) =>
        obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? (prop.GetString() ?? string.Empty).Trim()
            : string.Empty;

    private static DateOnly? TryReadDateOnly(JsonElement obj, string propName)
    {
        var raw = TryReadString(obj, propName);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var datePart = raw.Length >= 10 ? raw[..10] : raw;
        return DateOnly.TryParseExact(datePart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;
    }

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
        _pacingLock.Dispose();
    }
}
