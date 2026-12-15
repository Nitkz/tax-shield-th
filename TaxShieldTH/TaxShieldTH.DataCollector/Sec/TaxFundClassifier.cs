using TaxShieldTH.Domain.Enums;

namespace TaxShieldTH.DataCollector.Sec;

/// <summary>
/// Classifies SEC mutual fund records into active Thai tax-deductible funds (ThaiESG / RMF)
/// and assigns an asset-class policy for Explorer filtering and benchmark mapping.
/// </summary>
public static class TaxFundClassifier
{
    public static bool TryClassify(
        string? fundStatus,
        string? projAbbrName,
        string? projNameTh,
        string? projNameEn,
        out TaxFundType taxType,
        out TaxFundAssetPolicy assetPolicy)
    {
        taxType = default;
        assetPolicy = default;

        var normalizedStatus = fundStatus?.Trim();
        if (!string.Equals(normalizedStatus, "RG", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(normalizedStatus, "Registered", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var abbr = (projAbbrName ?? string.Empty).Trim();
        var th = (projNameTh ?? string.Empty).Trim();
        var en = (projNameEn ?? string.Empty).Trim();
        var combined = $"{abbr} {th} {en}";

        if (string.IsNullOrWhiteSpace(combined))
        {
            return false;
        }

        // Exclude legacy LTF/SSF funds that are not eligible for new Tax Year 2569 deductions
        if (ContainsToken(abbr, "LTF") || ContainsToken(abbr, "SSF") || ContainsToken(abbr, "SSFX"))
        {
            return false;
        }

        var isThaiEsg =
            abbr.Contains("THAIESG", StringComparison.OrdinalIgnoreCase) ||
            abbr.Contains("THAI ESG", StringComparison.OrdinalIgnoreCase) ||
            th.Contains("ไทยเพื่อความยั่งยืน", StringComparison.OrdinalIgnoreCase) ||
            en.Contains("THAI ESG", StringComparison.OrdinalIgnoreCase) ||
            en.Contains("THAIESG", StringComparison.OrdinalIgnoreCase);

        var isRmf =
            !isThaiEsg &&
            (ContainsToken(abbr, "RMF") ||
             abbr.EndsWith("RMF", StringComparison.OrdinalIgnoreCase) ||
             th.Contains("เพื่อการเลี้ยงชีพ", StringComparison.OrdinalIgnoreCase) ||
             en.Contains("RETIREMENT MUTUAL FUND", StringComparison.OrdinalIgnoreCase));

        if (!isThaiEsg && !isRmf)
        {
            return false;
        }

        taxType = isThaiEsg ? TaxFundType.ThaiESG : TaxFundType.RMF;
        assetPolicy = ClassifyAssetPolicy(combined, taxType);
        return true;
    }

    public static TaxFundAssetPolicy ClassifyAssetPolicy(string combinedName, TaxFundType taxType)
    {
        if (ContainsAny(combinedName, "GOLD", "ทองคำ", "REIT", "INFRA", "PROPERTY", "อสังหา"))
        {
            return TaxFundAssetPolicy.GoldAndAlternative;
        }

        if (ContainsAny(combinedName, "TECH", "AI ", " AI", "SEMI", "CHIP", "ROBOT", "HEALTH", "BIO", "CLEAN", "CYBER", "INNO", "DIGITAL", "CLOUD"))
        {
            return TaxFundAssetPolicy.TechAndThematic;
        }

        if (ContainsAny(combinedName, "S&P", "SP500", "NASDAQ", "NDQ", "อเมริกา", "สหรัฐ") ||
            ContainsToken(combinedName, "USA") ||
            ContainsToken(combinedName, "US"))
        {
            return TaxFundAssetPolicy.UsEquity;
        }

        if (ContainsAny(combinedName, "CHINA", "CSI", "HSI", "VIETNAM", "VN ", "INDIA", "JAPAN", "NIKKEI", "ASIA", "ASEAN", "EUROPE", "EU ", "KOREA", "TAIWAN", "จีน", "เวียดนาม", "อินเดีย", "ญี่ปุ่น", "เอเชีย", "ยุโรป"))
        {
            return TaxFundAssetPolicy.RegionalAsiaEquity;
        }

        if (ContainsAny(combinedName, "GLOBAL", "WORLD", "ACWI", "MSCI", "ทั่วโลก", "โลก"))
        {
            return TaxFundAssetPolicy.GlobalEquity;
        }

        if (ContainsAny(combinedName, "MIX", "BALANCED", "FLEX", "ALLOCATION", "ผสม"))
        {
            return TaxFundAssetPolicy.MixedAllocation;
        }

        if (ContainsAny(combinedName, "GB", "GOV", "SOVEREIGN", "พันธบัตร", "รัฐบาล"))
        {
            return TaxFundAssetPolicy.SovereignAndGovBond;
        }

        if (ContainsAny(combinedName, "BOND", "FIXED", "FIX ", "INCOME", "DEBT", "MONEY", "MMF", "CASH", "ตราสารหนี้", "ตลาดเงิน"))
        {
            return TaxFundAssetPolicy.CorporateAndFixedIncome;
        }

        if (ContainsAny(combinedName, "SET50", "SET100", "SETESG", "INDEX", "PASSIVE", "TDEX", "ดัชนี"))
        {
            return TaxFundAssetPolicy.ThaiEquityPassive;
        }

        if (taxType == TaxFundType.ThaiESG)
        {
            return TaxFundAssetPolicy.ThaiEquityActive;
        }

        return ContainsAny(combinedName, "THAI", "SET", "หุ้นไทย", "ปันผล", "DIVIDEND")
            ? TaxFundAssetPolicy.ThaiEquityActive
            : TaxFundAssetPolicy.GlobalEquity;
    }

    public static FundCategory ToFundCategory(TaxFundType taxType, TaxFundAssetPolicy policy) =>
        (taxType, policy) switch
        {
            (TaxFundType.ThaiESG, TaxFundAssetPolicy.SovereignAndGovBond or TaxFundAssetPolicy.CorporateAndFixedIncome or TaxFundAssetPolicy.MixedAllocation)
                => FundCategory.ThaiESG_Bond,
            (TaxFundType.ThaiESG, _)
                => FundCategory.ThaiESG_Equity,
            (TaxFundType.RMF, TaxFundAssetPolicy.UsEquity)
                => FundCategory.RMF_US,
            _ => FundCategory.RMF_Global
        };

    public static string ToDefaultBenchmark(TaxFundAssetPolicy policy) =>
        policy switch
        {
            TaxFundAssetPolicy.UsEquity or TaxFundAssetPolicy.TechAndThematic => "SPX",
            TaxFundAssetPolicy.ThaiEquityPassive or TaxFundAssetPolicy.ThaiEquityActive => "SETESG",
            TaxFundAssetPolicy.SovereignAndGovBond or TaxFundAssetPolicy.CorporateAndFixedIncome => "NONE",
            _ => "MSCI_WORLD"
        };

    public static List<string> ToHolidayCountries(TaxFundAssetPolicy policy) =>
        policy switch
        {
            TaxFundAssetPolicy.UsEquity or TaxFundAssetPolicy.TechAndThematic => ["TH", "US"],
            TaxFundAssetPolicy.GlobalEquity or TaxFundAssetPolicy.RegionalAsiaEquity or TaxFundAssetPolicy.GoldAndAlternative => ["TH", "US", "LU"],
            _ => ["TH"]
        };

    private static bool ContainsAny(string text, params string[] keywords)
    {
        foreach (var kw in keywords)
        {
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsToken(string text, string token)
    {
        var idx = text.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            var beforeOk = idx == 0 || !char.IsLetterOrDigit(text[idx - 1]);
            var afterIdx = idx + token.Length;
            var afterOk = afterIdx == text.Length || !char.IsLetterOrDigit(text[afterIdx]);
            if (beforeOk && afterOk)
            {
                return true;
            }
            idx = text.IndexOf(token, idx + 1, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
