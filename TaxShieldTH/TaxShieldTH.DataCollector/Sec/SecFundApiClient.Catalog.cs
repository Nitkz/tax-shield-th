using System.Net;
using System.Text.Json;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.DataCollector.Sec;

public sealed partial class SecFundApiClient
{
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

        var (v2Supported, v2AmcCount, v2ProfilesScanned, v2ErrorResult) = await TrySyncCatalogV2Async(
            baseUrl, key, secOpts.PortalUrl, existingByProjId, discovered, progress, ct).ConfigureAwait(false);

        if (v2ErrorResult is not null)
        {
            progress?.Report(new CatalogSyncProgress(0, v2ProfilesScanned, discovered.Count, v2AmcCount, true, false, v2ErrorResult.Message));
            return v2ErrorResult;
        }

        int amcCount = v2AmcCount;
        int totalScanned = v2ProfilesScanned;
        if (!v2Supported)
        {
            var (v1AmcCount, v1Scanned, v1ErrorResult) = await SyncCatalogV1Async(
                baseUrl, key, secOpts.PortalUrl, existingByProjId, discovered, progress, ct).ConfigureAwait(false);
            if (v1ErrorResult is not null)
            {
                return v1ErrorResult;
            }
            amcCount = v1AmcCount;
            totalScanned = v1Scanned;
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
                AssetPolicy = catalogItem?.AssetPolicy ?? existingFund.AssetPolicy,
                PolicyDesc = existingFund.PolicyDesc ?? catalogItem?.PolicyDesc,
                InvestmentPolicyDesc = existingFund.InvestmentPolicyDesc ?? catalogItem?.InvestmentPolicyDesc,
                ManagementStyle = existingFund.ManagementStyle ?? catalogItem?.ManagementStyle,
                FeederMasterFundName = existingFund.FeederMasterFundName ?? catalogItem?.FeederMasterFundName,
                FeederCountry = existingFund.FeederCountry ?? catalogItem?.FeederCountry,
                FxPolicyDesc = existingFund.FxPolicyDesc ?? catalogItem?.FxPolicyDesc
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
                HolidayCountries = TaxFundClassifier.ToHolidayCountries(catalogItem.AssetPolicy),
                PolicyDesc = catalogItem.PolicyDesc,
                InvestmentPolicyDesc = catalogItem.InvestmentPolicyDesc,
                ManagementStyle = catalogItem.ManagementStyle,
                FeederMasterFundName = catalogItem.FeederMasterFundName,
                FeederCountry = catalogItem.FeederCountry,
                FxPolicyDesc = catalogItem.FxPolicyDesc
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
            if (!SecJsonHelpers.TryGetItemsArray(doc.RootElement, out var items) || items.GetArrayLength() == 0)
            {
                break;
            }

            profilesScanned += items.GetArrayLength();
            foreach (var elem in items.EnumerateArray())
            {
                var amcId = SecJsonHelpers.TryReadString(elem, "unique_id");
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

            cursor = SecJsonHelpers.TryReadNextCursor(doc.RootElement);
            if (string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        return (true, amcIds.Count, profilesScanned, null);
    }

    private async Task<(int AmcCount, int ProfilesScanned, DataSyncItemResult? ErrorResult)> SyncCatalogV1Async(
        string baseUrl,
        string key,
        string portalUrl,
        IReadOnlyDictionary<string, TaxFundCatalogItem> existingByProjId,
        Dictionary<string, TaxFundCatalogItem> discovered,
        IProgress<CatalogSyncProgress>? progress,
        CancellationToken ct)
    {
        using var amcResp = await SendThrottledGetAsync($"{baseUrl}/FundFactsheet/fund/amc", key, ct).ConfigureAwait(false);
        if (amcResp is null)
        {
            return (0, 0, new DataSyncItemResult("SEC_CATALOG", false, false, 0, "เชื่อมต่อ SEC AMC API ไม่สำเร็จ"));
        }

        if (amcResp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return (0, 0, new DataSyncItemResult(
                "SEC_CATALOG",
                false,
                false,
                0,
                $"SEC Factsheet Key ไม่ถูกต้องหรือหมดอายุ (HTTP {(int)amcResp.StatusCode}) — ตรวจสอบได้ที่ {portalUrl}"));
        }

        if (!amcResp.IsSuccessStatusCode)
        {
            return (0, 0, new DataSyncItemResult("SEC_CATALOG", false, false, 0, $"SEC AMC API HTTP {(int)amcResp.StatusCode}"));
        }

        var amcJson = await amcResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var amcs = SecJsonHelpers.ParseAmcList(amcJson);
        if (amcs.Count == 0)
        {
            return (0, 0, new DataSyncItemResult("SEC_CATALOG", false, false, 0, "ไม่พบรายชื่อ บลจ. จาก SEC API"));
        }

        int totalScanned = 0;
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
            if (!SecJsonHelpers.TryGetItemsArray(doc.RootElement, out var items)) continue;

            totalScanned += items.GetArrayLength();
            AddCatalogItemsFromArray(items, existingByProjId, discovered, amcId, amcName);

            progress?.Report(new CatalogSyncProgress(
                PageNumber: amcIdx,
                TotalProfilesScanned: totalScanned,
                TaxFundsMatched: discovered.Count,
                AmcsDiscovered: amcIdx,
                IsCompleted: false,
                Succeeded: true,
                Message: $"กำลังดึง บลจ. {amcIdx}/{amcs.Count} ({amcName}) — พบ {discovered.Count} กองทุนลดหย่อนภาษี"));
        }

        return (amcs.Count, totalScanned, null);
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
            var projId = SecJsonHelpers.TryReadString(elem, "proj_id");
            var abbr = SecJsonHelpers.TryReadString(elem, "proj_abbr_name");
            var nameTh = SecJsonHelpers.TryReadString(elem, "proj_name_th");
            var nameEn = SecJsonHelpers.TryReadString(elem, "proj_name_en");
            var status = SecJsonHelpers.TryReadString(elem, "fund_status");

            if (string.IsNullOrWhiteSpace(projId) || string.IsNullOrWhiteSpace(abbr))
            {
                continue;
            }

            if (!TaxFundClassifier.TryClassify(status, abbr, nameTh, nameEn, out var taxType, out var assetPolicy))
            {
                continue;
            }

            var amcId = SecJsonHelpers.TryReadString(elem, "unique_id");
            if (string.IsNullOrWhiteSpace(amcId)) amcId = fallbackAmcId ?? string.Empty;

            var amcName = SecJsonHelpers.TryReadString(elem, "comp_name_th");
            if (string.IsNullOrWhiteSpace(amcName)) amcName = SecJsonHelpers.TryReadString(elem, "comp_name_en");
            if (string.IsNullOrWhiteSpace(amcName)) amcName = !string.IsNullOrWhiteSpace(fallbackAmcName) ? fallbackAmcName : amcId;

            var regisDate = SecJsonHelpers.TryReadDateOnly(elem, "regis_date");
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
                LastDeepSyncedAt = prev?.LastDeepSyncedAt,
                PolicyDesc = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "policy_desc")) ?? prev?.PolicyDesc,
                InvestmentPolicyDesc = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "investment_policy_desc")) ?? prev?.InvestmentPolicyDesc,
                ManagementStyle = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "management_style")) ?? prev?.ManagementStyle,
                FeederMasterFundName = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "feederfund_master_fund")) ?? prev?.FeederMasterFundName,
                FeederCountry = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "feederfund_country")) ?? prev?.FeederCountry,
                FxPolicyDesc = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "exchange_rate_protection_policy")) ?? prev?.FxPolicyDesc
            };
        }
    }
}
