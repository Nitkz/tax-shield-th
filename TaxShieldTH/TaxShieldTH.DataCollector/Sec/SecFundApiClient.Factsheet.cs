using System.Globalization;
using System.Net;
using System.Text.Json;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.DataCollector.Sec;

public sealed partial class SecFundApiClient
{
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

    private async Task<int?> FetchRiskLevelAsync(string baseUrl, string escapedProjId, string key, CancellationToken ct)
    {
        using var resp = await SendV2OrFallbackGetAsync(
            $"{baseUrl}/v2/fund/factsheet/risk-spectrum?proj_id={escapedProjId}&latest=true",
            $"{baseUrl}/FundFactsheet/fund/{escapedProjId}/suitability",
            key,
            ct).ConfigureAwait(false);

        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent) return null;

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var elem = SecJsonHelpers.UnwrapFirstElement(doc.RootElement);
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

    private async Task<(decimal? TerPct, decimal? FrontEndFeePct, decimal? SwitchingOutFeePct)> FetchFeeBreakdownAsync(
        string baseUrl,
        string escapedProjId,
        string key,
        CancellationToken ct)
    {
        using var resp = await SendV2OrFallbackGetAsync(
            $"{baseUrl}/v2/fund/factsheet/fees?proj_id={escapedProjId}&latest=true",
            $"{baseUrl}/FundFactsheet/fund/{escapedProjId}/fee",
            key,
            ct).ConfigureAwait(false);

        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent)
            return (null, null, null);

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!SecJsonHelpers.TryGetItemsArray(doc.RootElement, out var items)) return (null, null, null);

        decimal? explicitTer = null;
        decimal totalMgmtAndExpense = 0m;
        decimal? frontEndFee = null;
        decimal? switchingOutFee = null;

        foreach (var item in items.EnumerateArray())
        {
            var desc = item.TryGetProperty("fee_type_desc", out var d) ? (d.GetString() ?? string.Empty) : string.Empty;
            var actualVal = SecJsonHelpers.TryReadDecimal(item, "actual_value") ?? SecJsonHelpers.TryReadDecimal(item, "rate");
            if (!actualVal.HasValue || actualVal.Value < 0m) continue;

            if (desc.Contains("รวมค่าใช้จ่าย", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("ค่าใช้จ่ายรวม", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Total Expense", StringComparison.OrdinalIgnoreCase) ||
                desc.Contains("Total Fee", StringComparison.OrdinalIgnoreCase))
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

    private async Task<FxPolicyType> FetchFxPolicyAsync(
        string baseUrl,
        string escapedProjId,
        string key,
        FxPolicyType fallback,
        CancellationToken ct)
    {
        using var resp = await SendV2OrFallbackGetAsync(
            $"{baseUrl}/v2/fund/general-info/profiles?proj_id={escapedProjId}",
            $"{baseUrl}/FundFactsheet/fund/{escapedProjId}/policy",
            key,
            ct).ConfigureAwait(false);

        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent) return fallback;

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var textToInspect = json;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var elem = SecJsonHelpers.UnwrapFirstElement(doc.RootElement);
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
