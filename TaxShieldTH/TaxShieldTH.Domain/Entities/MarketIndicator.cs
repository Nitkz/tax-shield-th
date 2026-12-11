using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace TaxShieldTH.Domain.Entities;

public static class BenchmarkSymbols
{
    public const string None = "NONE";
    public const string Spx = "SPX";
    public const string MsciWorld = "MSCI_WORLD";
    public const string SetEsg = "SETESG";
    public const string UsdThb = "USDTHB";
}

public sealed record MarketIndicator
{
    [Key, Required] public string Id { get; init; } = string.Empty;
    [Required] public string Symbol { get; init; } = string.Empty;
    public DateOnly Date { get; init; }
    public decimal Close { get; init; }
    public decimal? Sma20 { get; init; }
    public decimal? Sma200 { get; init; }
    public decimal? Rsi14 { get; init; }

    public static string CreateId(string symbol, DateOnly date) =>
        $"{symbol.Trim().ToUpperInvariant()}:{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

    public static MarketIndicator Create(
        string symbol,
        DateOnly date,
        decimal close,
        decimal? sma20 = null,
        decimal? sma200 = null,
        decimal? rsi14 = null) =>
        new()
        {
            Id = CreateId(symbol, date),
            Symbol = symbol.Trim().ToUpperInvariant(),
            Date = date,
            Close = close,
            Sma20 = sma20,
            Sma200 = sma200,
            Rsi14 = rsi14
        };
}
