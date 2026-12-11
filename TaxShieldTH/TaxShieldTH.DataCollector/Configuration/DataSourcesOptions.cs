namespace TaxShieldTH.DataCollector.Configuration;

public sealed class DataSourcesOptions
{
    public const string SectionName = "DataSources";

    public int CacheRefreshHours { get; set; } = 12;
    public SecApiOptions SecApi { get; set; } = new();
    public BotApiOptions BotApi { get; set; } = new();
    public MarketDataOptions MarketData { get; set; } = new();
}

public sealed class SecApiOptions
{
    public string PortalUrl { get; set; } = "https://secopendata.sec.or.th/sec-open-apis";
    public string BaseUrl { get; set; } = "https://api.sec.or.th";
    public string FactsheetSubscriptionKey { get; set; } = string.Empty;
    public string DailyInfoSubscriptionKey { get; set; } = string.Empty;
    public int MaxRequestsPerSecond { get; set; } = 4;
    public int MaxIncrementalDaysPerSync { get; set; } = 90;
}

public sealed class BotApiOptions
{
    public string BaseUrl { get; set; } = "https://gateway.api.bot.or.th";
    public string ApiKey { get; set; } = string.Empty;
}

public sealed class MarketDataOptions
{
    public int MaxFreeFeedRequestsPerSecond { get; set; } = 2;
    public string YahooChartBaseUrl { get; set; } = "https://query1.finance.yahoo.com/v8/finance/chart";
    public string StooqCsvBaseUrl { get; set; } = "https://stooq.com/q/d/l/";
    public string FrankfurterBaseUrl { get; set; } = "https://api.frankfurter.dev/v1";
    public string NagerHolidayBaseUrl { get; set; } = "https://date.nager.at/api/v3";

    public Dictionary<string, MarketSymbolMapping> Symbols { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SPX"] = new() { Yahoo = "^GSPC", Stooq = "^spx" },
        ["MSCI_WORLD"] = new() { Yahoo = "URTH", Stooq = "urth.us" },
        ["SETESG"] = new() { Yahoo = "TDEX.BK", YahooBackup = "BMSCITH.BK", Stooq = "thd.us" },
        ["USDTHB"] = new() { Yahoo = "THB=X", Stooq = "usdthb" }
    };
}

public sealed class MarketSymbolMapping
{
    public string Yahoo { get; set; } = string.Empty;
    public string? YahooBackup { get; set; }
    public string Stooq { get; set; } = string.Empty;
}
