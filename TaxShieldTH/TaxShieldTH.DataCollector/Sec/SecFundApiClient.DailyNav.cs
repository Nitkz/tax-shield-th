using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.DataCollector.Sec;

public sealed partial class SecFundApiClient
{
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
        var existingCount = await _navRepository.CountByFundAsync(fund.FundCode, ct).ConfigureAwait(false);
        var startDate = latestInDb.HasValue
            ? latestInDb.Value.AddDays(1)
            : earliestAllowed;

        if (startDate < earliestAllowed)
        {
            startDate = earliestAllowed;
        }

        // SEC v2 supports 100 days per call; backfill up to 3 years (1095 days) when fund has < 120 records
        var v2StartDate = existingCount < 120
            ? targetEnd.AddDays(-1095)
            : startDate;

        if (v2StartDate > targetEnd && startDate > targetEnd)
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
            baseUrl, projId, fund.FundCode, v2StartDate, targetEnd, key, secOpts.PortalUrl, ct).ConfigureAwait(false);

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
            var (v1Records, v1Error) = await TryFetchDailyNavV1Async(
                baseUrl, projId, fund.FundCode, startDate, targetEnd, key, secOpts.PortalUrl, ct).ConfigureAwait(false);
            if (v1Error is not null)
            {
                return v1Error;
            }
            fetchedRecords.AddRange(v1Records);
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

    public static decimal? TryParseSecDailyNav(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var elem = SecJsonHelpers.UnwrapFirstElement(doc.RootElement);
        if (elem.ValueKind != JsonValueKind.Object) return null;

        return SecJsonHelpers.TryReadDecimal(elem, "last_val") ?? SecJsonHelpers.TryReadDecimal(elem, "nav");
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
            if (SecJsonHelpers.TryGetItemsArray(doc.RootElement, out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (!item.TryGetProperty("nav_date", out var dProp) ||
                        !DateOnly.TryParseExact(dProp.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var navDate))
                    {
                        continue;
                    }

                    var navVal = SecJsonHelpers.TryReadDecimal(item, "last_val") ?? SecJsonHelpers.TryReadDecimal(item, "nav");
                    if (navVal.HasValue && navVal.Value > 0m)
                    {
                        records.Add(NavRecord.Create(fundCode, navDate, navVal.Value));
                    }
                }
            }

            cursor = SecJsonHelpers.TryReadNextCursor(doc.RootElement);
            if (string.IsNullOrWhiteSpace(cursor))
            {
                break;
            }
        }

        return (true, records, null);
    }

    private async Task<(List<NavRecord> Records, DataSyncItemResult? AuthError)> TryFetchDailyNavV1Async(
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
        for (var date = startDate; date <= endDate; date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            var dateIso = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var url = $"{baseUrl}/FundDailyInfo/{escapedProjId}/dailynav/{dateIso}";

            using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
            if (resp is null || resp.StatusCode == HttpStatusCode.NoContent)
            {
                continue;
            }

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _logger.LogWarning("SEC DailyNAV authentication failed ({Status}) for {Fund}. Verify DailyInfoSubscriptionKey from {PortalUrl}", (int)resp.StatusCode, fundCode, portalUrl);
                return (records, new DataSyncItemResult(
                    $"SEC_NAV:{fundCode}",
                    Succeeded: false,
                    UsedCache: true,
                    RecordsUpserted: 0,
                    Message: $"SEC DailyInfo Key ไม่ถูกต้องหรือหมดอายุ (HTTP {(int)resp.StatusCode}) — ตรวจสอบ Key ได้ที่ {portalUrl}"));
            }

            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("SEC DailyNAV HTTP {Status} for {Fund} on {Date}", (int)resp.StatusCode, fundCode, dateIso);
                continue;
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var navVal = TryParseSecDailyNav(json);
            if (navVal.HasValue && navVal.Value > 0m)
            {
                records.Add(NavRecord.Create(fundCode, date, navVal.Value));
            }
        }

        return (records, null);
    }
}
