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
        var profile = await FetchProfileDetailsAsync(baseUrl, projId, key, fund.FxPolicy, ct).ConfigureAwait(false);
        var (factsheetPdfUrl, amcFactsheetUrl) = await FetchFactsheetUrlsAsync(baseUrl, projId, key, ct).ConfigureAwait(false);

        TaxFundCatalogItem? catalogItem = null;
        if (_catalogRepository is not null)
        {
            catalogItem = await _catalogRepository.GetByProjIdAsync(fund.SecProjId, ct).ConfigureAwait(false)
                ?? await _catalogRepository.GetByFundCodeAsync(fund.FundCode, ct).ConfigureAwait(false);
        }

        // Preserve local MasterFundTerPct, BenchmarkSymbol, HolidayCountries, and LastTaxOrderDateOverride
        var updated = fund with
        {
            RiskLevel = riskLevel ?? fund.RiskLevel,
            TerPct = terPct ?? fund.TerPct,
            FrontEndFeeActualPct = frontEndFeePct ?? fund.FrontEndFeeActualPct,
            SwitchingOutFeeActualPct = switchingOutFeePct ?? fund.SwitchingOutFeeActualPct,
            FxPolicy = profile.FxPolicy,
            PolicyDesc = profile.PolicyDesc ?? fund.PolicyDesc ?? catalogItem?.PolicyDesc,
            InvestmentPolicyDesc = profile.InvestmentPolicyDesc ?? fund.InvestmentPolicyDesc ?? catalogItem?.InvestmentPolicyDesc,
            ManagementStyle = profile.ManagementStyle ?? fund.ManagementStyle ?? catalogItem?.ManagementStyle,
            FeederMasterFundName = profile.FeederMasterFundName ?? fund.FeederMasterFundName ?? catalogItem?.FeederMasterFundName,
            FeederCountry = profile.FeederCountry ?? fund.FeederCountry ?? catalogItem?.FeederCountry,
            FxPolicyDesc = profile.FxPolicyDesc ?? fund.FxPolicyDesc ?? catalogItem?.FxPolicyDesc,
            FactsheetPdfUrl = factsheetPdfUrl ?? fund.FactsheetPdfUrl,
            AmcFactsheetUrl = amcFactsheetUrl ?? fund.AmcFactsheetUrl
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

    private sealed record SecProfileDetails(
        FxPolicyType FxPolicy,
        string? PolicyDesc = null,
        string? InvestmentPolicyDesc = null,
        string? ManagementStyle = null,
        string? FeederMasterFundName = null,
        string? FeederCountry = null,
        string? FxPolicyDesc = null);

    private async Task<SecProfileDetails> FetchProfileDetailsAsync(
        string baseUrl,
        string escapedProjId,
        string key,
        FxPolicyType fallback,
        CancellationToken ct)
    {
        using var resp = await SendV2OrFallbackGetAsync(
            $"{baseUrl}/v2/fund/general-info/profiles?project_info={escapedProjId}&page_size=10",
            $"{baseUrl}/FundFactsheet/fund/{escapedProjId}/policy",
            key,
            ct).ConfigureAwait(false);

        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent)
            return new SecProfileDetails(fallback);

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var textToInspect = json;
        string? policyDesc = null;
        string? investmentPolicyDesc = null;
        string? managementStyle = null;
        string? feederMasterFundName = null;
        string? feederCountry = null;
        string? fxPolicyDesc = null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var elem = SecJsonHelpers.UnwrapFirstElement(doc.RootElement);
            if (elem.ValueKind == JsonValueKind.Object)
            {
                policyDesc = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "policy_desc"));
                investmentPolicyDesc = CleanPolicyDescription(SecJsonHelpers.TryReadString(elem, "investment_policy_desc"));
                managementStyle = FormatManagementStyle(SecJsonHelpers.TryReadString(elem, "management_style"));
                feederMasterFundName = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "feederfund_master_fund"));
                feederCountry = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "feederfund_country"));
                fxPolicyDesc = NullIfEmpty(SecJsonHelpers.TryReadString(elem, "exchange_rate_protection_policy"));

                if (!string.IsNullOrWhiteSpace(fxPolicyDesc))
                {
                    textToInspect = fxPolicyDesc;
                }
            }
        }
        catch (JsonException)
        {
            // Fallback to raw JSON substring check
        }

        var resolvedFx = fallback;
        if (textToInspect.Contains("ไม่ป้องกัน", StringComparison.OrdinalIgnoreCase) ||
            textToInspect.Contains("Unhedged", StringComparison.OrdinalIgnoreCase))
        {
            resolvedFx = FxPolicyType.Unhedged;
        }
        else if (textToInspect.Contains("ดุลยพินิจ", StringComparison.OrdinalIgnoreCase) ||
                 textToInspect.Contains("Dynamic", StringComparison.OrdinalIgnoreCase))
        {
            resolvedFx = FxPolicyType.Dynamic;
        }
        else if (textToInspect.Contains("ทั้งหมด", StringComparison.OrdinalIgnoreCase) ||
                 textToInspect.Contains("เกือบทั้งหมด", StringComparison.OrdinalIgnoreCase) ||
                 textToInspect.Contains("Hedged", StringComparison.OrdinalIgnoreCase))
        {
            resolvedFx = FxPolicyType.Hedged;
        }

        return new SecProfileDetails(
            resolvedFx,
            policyDesc,
            investmentPolicyDesc,
            managementStyle,
            feederMasterFundName,
            feederCountry,
            fxPolicyDesc);
    }

    private async Task<(string? PdfUrl, string? AmcUrl)> FetchFactsheetUrlsAsync(
        string baseUrl,
        string escapedProjId,
        string key,
        CancellationToken ct)
    {
        var url = $"{baseUrl}/v2/fund/factsheet/urls?proj_id={escapedProjId}&page_size=100";
        using var resp = await SendThrottledGetAsync(url, key, ct).ConfigureAwait(false);
        if (resp is null || !resp.IsSuccessStatusCode || resp.StatusCode == HttpStatusCode.NoContent)
            return (null, null);

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!SecJsonHelpers.TryGetItemsArray(doc.RootElement, out var items))
            return (null, null);

        DateOnly? latestDate = null;
        string? bestPdf = null;
        string? bestAmc = null;

        foreach (var item in items.EnumerateArray())
        {
            var pdf = NullIfEmpty(SecJsonHelpers.TryReadString(item, "pdf_factsheet"));
            var amc = NullIfEmpty(SecJsonHelpers.TryReadString(item, "amc_url_factsheet"));
            if (pdf is null && amc is null) continue;

            var asOf = SecJsonHelpers.TryReadDateOnly(item, "as_of_date");
            if (!latestDate.HasValue || (asOf.HasValue && asOf.Value >= latestDate.Value))
            {
                latestDate = asOf ?? latestDate;
                if (pdf is not null) bestPdf = pdf;
                if (amc is not null) bestAmc = amc;
            }
        }

        return (bestPdf, bestAmc);
    }

    private static string? FormatManagementStyle(string raw) =>
        raw.Trim().ToUpperInvariant() switch
        {
            "" => null,
            "AM" => "AM (Active Management — มุ่งหวังผลตอบแทนสูงกว่าดัชนี)",
            "AN" => "AN (Feeder Active — กองหลักมุ่งหวังสูงกว่าดัชนี)",
            "PM" => "PM (Passive / Index Tracking — เคลื่อนไหวตามดัชนี)",
            "PN" => "PN (Feeder Passive — กองหลักเคลื่อนไหวตามดัชนี)",
            "IM" => "IM (Inverse Management — ตรงข้ามดัชนี)",
            _ => raw.Trim()
        };

    private static string? CleanPolicyDescription(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var text = raw.Trim();
        // SEC API docs note investment_policy_desc may be Base64-encoded or HTML
        if (!text.Contains(' ') && text.Length >= 16 && text.Length % 4 == 0)
        {
            try
            {
                var bytes = Convert.FromBase64String(text);
                var decoded = System.Text.Encoding.UTF8.GetString(bytes);
                if (!string.IsNullOrWhiteSpace(decoded))
                {
                    text = decoded;
                }
            }
            catch (FormatException)
            {
                // Not Base64; keep original text
            }
        }

        if (text.Contains('<') && text.Contains('>'))
        {
            text = System.Text.RegularExpressions.Regex.Replace(text, @"<\s*br\s*/?>|</\s*(p|div|li|tr|h[1-6])\s*>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            text = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", " ");
            text = System.Net.WebUtility.HtmlDecode(text);
        }

        // Collapse horizontal whitespace while preserving line breaks
        text = System.Text.RegularExpressions.Regex.Replace(text, @"[^\S\r\n]+", " ");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*\n\s*", "\n");
        // Break numbered clauses (e.g. " 2. ", " 3. ") and key SEC section headers onto new lines
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<=[^\n])\s+(?=(?:[1-9]\d?\.\s+|สรุปข้อมูลส[ำา]คัญ|หมายเหตุ\s*:))", "\n\n");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\n{3,}", "\n\n").Trim();

        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
