using System.Globalization;
using System.Text;
using TaxShieldTH.DataCollector.Validation;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.DataCollector.Import;

public sealed class CsvNavImportService(
    INavRecordRepository navRepository,
    DataValidationService? validator = null) : ICsvNavImportService
{
    private readonly DataValidationService _validator = validator ?? new DataValidationService();
    private static readonly string[] SupportedDateFormats =
    [
        "yyyy-MM-dd",
        "yyyy/MM/dd",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "MM/dd/yyyy"
    ];

    public async Task<CsvImportResult> ImportCsvAsync(
        Stream csvStream,
        string? defaultFundCode = null,
        CancellationToken ct = default)
    {
        using var reader = new StreamReader(csvStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var content = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        return await ImportCsvAsync(content, defaultFundCode, ct).ConfigureAwait(false);
    }

    public async Task<CsvImportResult> ImportCsvAsync(
        string csvContent,
        string? defaultFundCode = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return new CsvImportResult(0, 0, 0, ["ไฟล์ CSV ว่างเปล่า"]);
        }

        var lines = csvContent
            .TrimStart('\uFEFF')
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var parsedRecords = new List<NavRecord>();
        var warnings = new List<string>();
        int rowsRead = 0;
        int rowsSkipped = 0;

        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var rawLine = lines[lineIndex];
            if (string.IsNullOrWhiteSpace(rawLine) || rawLine.StartsWith('#')) continue;

            var cols = SplitCsvLine(rawLine);
            if (cols.Count < 2)
            {
                rowsSkipped++;
                warnings.Add($"บรรทัดที่ {lineIndex + 1}: จำนวนคอลัมน์ไม่ครบ");
                continue;
            }

            // Skip header row automatically
            if (lineIndex == 0 && IsHeaderRow(cols))
            {
                continue;
            }

            rowsRead++;
            string? fundCode;
            string dateToken;
            string navToken;

            if (cols.Count >= 3 && !TryParseDate(cols[0], out _))
            {
                fundCode = cols[0];
                dateToken = cols[1];
                navToken = cols[2];
            }
            else
            {
                fundCode = defaultFundCode;
                dateToken = cols[0];
                navToken = cols[1];
            }

            if (string.IsNullOrWhiteSpace(fundCode))
            {
                rowsSkipped++;
                warnings.Add($"บรรทัดที่ {lineIndex + 1}: ไม่ได้ระบุรหัสกองทุน (FundCode)");
                continue;
            }

            if (!TryParseDate(dateToken, out var date))
            {
                rowsSkipped++;
                warnings.Add($"บรรทัดที่ {lineIndex + 1}: รูปแบบวันที่ไม่ถูกต้อง '{dateToken}'");
                continue;
            }

            if (!decimal.TryParse(navToken.Replace(",", string.Empty), NumberStyles.Any, CultureInfo.InvariantCulture, out var nav) ||
                nav <= 0m)
            {
                rowsSkipped++;
                warnings.Add($"บรรทัดที่ {lineIndex + 1}: ค่า NAV ไม่ถูกต้อง '{navToken}'");
                continue;
            }

            parsedRecords.Add(NavRecord.Create(fundCode, date, Math.Round(nav, 4)));
        }

        var cleanedToUpsert = new List<NavRecord>(parsedRecords.Count);
        foreach (var group in parsedRecords.GroupBy(r => r.FundCode, StringComparer.OrdinalIgnoreCase))
        {
            var latestExisting = await navRepository.GetLatestAsync(group.Key, ct).ConfigureAwait(false);
            var minIncomingDate = group.Min(x => x.Date);
            decimal? anchor = latestExisting is not null && latestExisting.Date < minIncomingDate
                ? latestExisting.Nav
                : null;

            var validation = _validator.ValidateNavSeries(group.Key, group, anchor);
            cleanedToUpsert.AddRange(validation.CleanedSeries);
            warnings.AddRange(validation.Warnings);
        }

        var upserted = cleanedToUpsert.Count > 0
            ? await navRepository.UpsertBulkAsync(cleanedToUpsert, ct).ConfigureAwait(false)
            : 0;

        return new CsvImportResult(rowsRead, upserted, rowsSkipped, warnings);
    }

    private static bool IsHeaderRow(IReadOnlyList<string> cols) =>
        cols.Any(c =>
            c.Equals("date", StringComparison.OrdinalIgnoreCase) ||
            c.Equals("nav", StringComparison.OrdinalIgnoreCase) ||
            c.Equals("fundcode", StringComparison.OrdinalIgnoreCase) ||
            c.Equals("fund_code", StringComparison.OrdinalIgnoreCase));

    private static bool TryParseDate(string token, out DateOnly date)
    {
        var cleaned = token.Trim();
        if (DateOnly.TryParseExact(cleaned, SupportedDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            // Convert Thai Buddhist Era year (e.g. 2569) to Gregorian year (2026) if encountered
            if (date.Year >= 2400)
            {
                date = new DateOnly(date.Year - 543, date.Month, date.Day);
            }
            return true;
        }
        return false;
    }

    private static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>(4);
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (var ch in line)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (ch == ',' && !inQuotes)
            {
                result.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        result.Add(current.ToString().Trim());
        return result;
    }
}
