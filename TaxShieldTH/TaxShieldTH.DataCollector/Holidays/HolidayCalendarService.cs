using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.DataCollector.Holidays;

public sealed class HolidayCalendarService(
    HttpClient httpClient,
    IOptions<DataSourcesOptions> options,
    ILogger<HolidayCalendarService> logger) : IHolidayCalendarService
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<HolidayEntry>> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<HolidayEntry>> GetHolidaysAsync(
        int year,
        string countryCode,
        CancellationToken ct = default)
    {
        var normalizedYear = year >= 2400 ? year - 543 : year;
        var country = countryCode.Trim().ToUpperInvariant();
        var cacheKey = $"{country}:{normalizedYear}";

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var loaded = country == "TH"
            ? await LoadThaiHolidaysAsync(normalizedYear, ct).ConfigureAwait(false)
            : await LoadForeignHolidaysAsync(normalizedYear, country, ct).ConfigureAwait(false);

        _cache[cacheKey] = loaded;
        return loaded;
    }

    public async Task<IReadOnlySet<DateOnly>> GetHolidayDatesAsync(
        int year,
        IEnumerable<string> countryCodes,
        CancellationToken ct = default)
    {
        var set = new HashSet<DateOnly>();
        foreach (var code in countryCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var entries = await GetHolidaysAsync(year, code, ct).ConfigureAwait(false);
            foreach (var e in entries)
            {
                set.Add(e.Date);
            }
        }
        return set;
    }

    public async Task<bool> IsBusinessDayAsync(
        DateOnly date,
        IEnumerable<string> countryCodes,
        CancellationToken ct = default)
    {
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return false;
        }

        var holidays = await GetHolidayDatesAsync(date.Year, countryCodes, ct).ConfigureAwait(false);
        return !holidays.Contains(date);
    }

    private async Task<IReadOnlyList<HolidayEntry>> LoadThaiHolidaysAsync(int year, CancellationToken ct)
    {
        var botOpts = options.Value.BotApi;
        if (!string.IsNullOrWhiteSpace(botOpts.ApiKey))
        {
            try
            {
                var url = $"{botOpts.BaseUrl.TrimEnd('/')}/financial-institutions-holidays/?year={year}";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Authorization", botOpts.ApiKey);
                using var resp = await httpClient.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var botHolidays = ParseBotHolidaysJson(json);
                    if (botHolidays.Count > 0) return botHolidays;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "BOT holiday API unavailable for {Year}; falling back to built-in Thai calendar.", year);
            }
        }

        return GetBuiltInThaiBankHolidays(year);
    }

    private async Task<IReadOnlyList<HolidayEntry>> LoadForeignHolidaysAsync(int year, string country, CancellationToken ct)
    {
        var nagerBase = options.Value.MarketData.NagerHolidayBaseUrl.TrimEnd('/');
        try
        {
            var url = $"{nagerBase}/PublicHolidays/{year}/{Uri.EscapeDataString(country)}";
            using var resp = await httpClient.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var dtos = JsonSerializer.Deserialize<List<NagerHolidayDto>>(json) ?? [];
                if (dtos.Count > 0)
                {
                    return dtos
                        .Select(d => new HolidayEntry(d.Date, country, string.IsNullOrWhiteSpace(d.Name) ? d.LocalName : d.Name))
                        .OrderBy(h => h.Date)
                        .ToList();
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Nager.Date holiday API failed for {Country} {Year}; using built-in market holidays.", country, year);
        }

        return GetBuiltInForeignMarketHolidays(year, country);
    }

    private static List<HolidayEntry> ParseBotHolidaysJson(string json)
    {
        var list = new List<HolidayEntry>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in data.EnumerateArray())
        {
            var dateStr = item.TryGetProperty("Date", out var d) ? d.GetString() : null;
            var desc = item.TryGetProperty("HolidayDescriptionThai", out var descTh)
                ? descTh.GetString()
                : (item.TryGetProperty("HolidayDescription", out var descEn) ? descEn.GetString() : "วันหยุดสถาบันการเงิน");

            if (DateOnly.TryParseExact(dateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                list.Add(new HolidayEntry(dt, "TH", desc ?? "วันหยุดสถาบันการเงิน"));
            }
        }

        return list.OrderBy(x => x.Date).ToList();
    }

    public static IReadOnlyList<HolidayEntry> GetBuiltInThaiBankHolidays(int year)
    {
        var entries = new List<HolidayEntry>
        {
            new(ObserveIfWeekend(new DateOnly(year, 1, 1)), "TH", "วันขึ้นปีใหม่"),
            new(ObserveIfWeekend(new DateOnly(year, 4, 6)), "TH", "วันจักรี"),
            new(new DateOnly(year, 4, 13), "TH", "วันสงกรานต์"),
            new(new DateOnly(year, 4, 14), "TH", "วันสงกรานต์"),
            new(new DateOnly(year, 4, 15), "TH", "วันสงกรานต์"),
            new(ObserveIfWeekend(new DateOnly(year, 5, 1)), "TH", "วันแรงงานแห่งชาติ"),
            new(ObserveIfWeekend(new DateOnly(year, 5, 4)), "TH", "วันฉัตรมงคล"),
            new(ObserveIfWeekend(new DateOnly(year, 6, 3)), "TH", "วันเฉลิมพระชนมพรรษาสมเด็จพระนางเจ้าฯ พระบรมราชินี"),
            new(ObserveIfWeekend(new DateOnly(year, 7, 28)), "TH", "วันเฉลิมพระชนมพรรษาพระบาทสมเด็จพระเจ้าอยู่หัว"),
            new(ObserveIfWeekend(new DateOnly(year, 8, 12)), "TH", "วันแม่แห่งชาติ"),
            new(ObserveIfWeekend(new DateOnly(year, 10, 13)), "TH", "วันนวมินทรมหาราช"),
            new(ObserveIfWeekend(new DateOnly(year, 10, 23)), "TH", "วันปิยมหาราช"),
            new(ObserveIfWeekend(new DateOnly(year, 12, 5)), "TH", "วันพ่อแห่งชาติ"),
            new(ObserveIfWeekend(new DateOnly(year, 12, 10)), "TH", "วันรัฐธรรมนูญ"),
            new(new DateOnly(year, 12, 31), "TH", "วันสิ้นปี")
        };

        return entries
            .GroupBy(x => x.Date)
            .Select(g => g.First())
            .OrderBy(x => x.Date)
            .ToList();
    }

    public static IReadOnlyList<HolidayEntry> GetBuiltInForeignMarketHolidays(int year, string country)
    {
        var list = new List<HolidayEntry>
        {
            new(ObserveNearestWeekday(new DateOnly(year, 1, 1)), country, "New Year's Day"),
            new(ObserveNearestWeekday(new DateOnly(year, 12, 25)), country, "Christmas Day")
        };

        if (country is "LU" or "IE" or "GB" or "DE")
        {
            list.Add(new HolidayEntry(ObserveIfWeekend(new DateOnly(year, 12, 26)), country, "Boxing / St. Stephen's Day"));
        }

        return list.OrderBy(x => x.Date).ToList();
    }

    private static DateOnly ObserveIfWeekend(DateOnly date) =>
        date.DayOfWeek switch
        {
            DayOfWeek.Saturday => date.AddDays(2),
            DayOfWeek.Sunday => date.AddDays(1),
            _ => date
        };

    private static DateOnly ObserveNearestWeekday(DateOnly date) =>
        date.DayOfWeek switch
        {
            DayOfWeek.Saturday => date.AddDays(-1),
            DayOfWeek.Sunday => date.AddDays(1),
            _ => date
        };

    private sealed class NagerHolidayDto
    {
        [JsonPropertyName("date")] public DateOnly Date { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("localName")] public string LocalName { get; set; } = string.Empty;
    }
}
