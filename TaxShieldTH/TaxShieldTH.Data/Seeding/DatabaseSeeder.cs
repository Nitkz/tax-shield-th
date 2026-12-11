using TaxShieldTH.Data.Context;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.Seeding;

public sealed class DatabaseSeeder(
    LiteDbContext context,
    ITaxProfileRepository taxProfileRepository,
    IFundMasterRepository fundMasterRepository,
    INavRecordRepository navRecordRepository,
    IMarketIndicatorRepository marketIndicatorRepository) : IDatabaseSeeder
{
    private static readonly DateOnly DefaultEndDate = new(2026, 12, 9);

    public async Task SeedAsync(CancellationToken ct = default)
    {
        await SeedTaxProfileAsync(ct).ConfigureAwait(false);
        var funds = await SeedFundMastersAsync(ct).ConfigureAwait(false);
        await SeedNavHistoryAsync(funds, ct).ConfigureAwait(false);
        await SeedMarketIndicatorsAsync(ct).ConfigureAwait(false);
    }

    private async Task SeedTaxProfileAsync(CancellationToken ct)
    {
        var hasProfile = await context.ExecuteAsync(db =>
            db.GetCollection<TaxProfile>(LiteDbContext.TaxProfilesCollection).Count() > 0, ct).ConfigureAwait(false);

        if (hasProfile) return;

        var defaultProfile = new TaxProfile
        {
            Id = 2569,
            TaxYear = 2569,
            NetIncomeBeforeDeduction = 1_166_098m,
            TargetBudget = 167_098m,
            BaseBracketCap = 166_098m,
            BaseBracketRate = 0.25m,
            OverflowBracketRate = 0.20m,
            EsgSharePct = 40m,
            BirthDate = new DateOnly(1988, 6, 15),
            FirstRmfPurchaseDate = new DateOnly(2024, 12, 18)
        };

        await taxProfileRepository.UpsertProfileAsync(defaultProfile, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<FundMaster>> SeedFundMastersAsync(CancellationToken ct)
    {
        var count = await fundMasterRepository.CountAsync(ct).ConfigureAwait(false);
        if (count > 0)
        {
            return await fundMasterRepository.GetAllAsync(ct).ConfigureAwait(false);
        }

        var defaultFunds = GetDefaultFunds();
        await fundMasterRepository.UpsertManyAsync(defaultFunds, ct).ConfigureAwait(false);
        return defaultFunds;
    }

    private async Task SeedNavHistoryAsync(IReadOnlyList<FundMaster> funds, CancellationToken ct)
    {
        var profiles = GetSeedSeriesProfiles();
        foreach (var fund in funds)
        {
            var existingCount = await navRecordRepository.CountByFundAsync(fund.FundCode, ct).ConfigureAwait(false);
            if (existingCount > 0) continue;

            if (!profiles.TryGetValue(fund.FundCode, out var spec))
            {
                spec = new NavSeedSpec(new DateOnly(2023, 12, 11), 10.0000m, 0.05m, 0.08m, 101);
            }

            var records = GenerateDeterministicNavSeries(fund.FundCode, spec, DefaultEndDate);
            await navRecordRepository.UpsertBulkAsync(records, ct).ConfigureAwait(false);
        }
    }

    private async Task SeedMarketIndicatorsAsync(CancellationToken ct)
    {
        var marketSpecs = new (string Symbol, decimal InitialPrice, decimal AnnualDrift, decimal AnnualVol, int Seed)[]
        {
            (BenchmarkSymbols.Spx, 5_950m, 0.11m, 0.135m, 501),
            (BenchmarkSymbols.MsciWorld, 168m, 0.095m, 0.125m, 502),
            (BenchmarkSymbols.SetEsg, 9.85m, 0.015m, 0.115m, 503),
            (BenchmarkSymbols.UsdThb, 33.10m, 0.018m, 0.055m, 504)
        };

        var startDate = new DateOnly(2024, 11, 1);
        foreach (var (symbol, initial, drift, vol, seed) in marketSpecs)
        {
            var count = await marketIndicatorRepository.CountBySymbolAsync(symbol, ct).ConfigureAwait(false);
            if (count > 0) continue;

            var indicators = GenerateDeterministicIndicators(symbol, startDate, DefaultEndDate, initial, drift, vol, seed);
            await marketIndicatorRepository.UpsertBulkAsync(indicators, ct).ConfigureAwait(false);
        }
    }

    public static IReadOnlyList<FundMaster> GetDefaultFunds() =>
    [
        new FundMaster
        {
            FundCode = "KKP GB THAIESG",
            SecProjId = "M0781_2566",
            FundNameTh = "กองทุนเปิดเคเคพี พันธบัตรรัฐบาลไทยเพื่อความยั่งยืน",
            AmcName = "บลจ.เกียรตินาคินภัทร",
            Category = FundCategory.ThaiESG_Bond,
            BenchmarkSymbol = BenchmarkSymbols.None,
            TerPct = 0.43m,
            MasterFundTerPct = 0.00m,
            FxPolicy = FxPolicyType.None,
            RiskLevel = 3,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 2,
            HolidayCountries = ["TH"]
        },
        new FundMaster
        {
            FundCode = "K-ESGSI-THAIESG",
            SecProjId = "M0612_2567",
            FundNameTh = "กองทุนเปิดเค ตราสารหนี้ภาครัฐไทยเพื่อความยั่งยืน",
            AmcName = "บลจ.กสิกรไทย",
            Category = FundCategory.ThaiESG_Bond,
            BenchmarkSymbol = BenchmarkSymbols.None,
            TerPct = 0.38m,
            MasterFundTerPct = 0.00m,
            FxPolicy = FxPolicyType.None,
            RiskLevel = 3,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 2,
            HolidayCountries = ["TH"]
        },
        new FundMaster
        {
            FundCode = "KKP SET50 ESG",
            SecProjId = "M0782_2566",
            FundNameTh = "กองทุนเปิดเคเคพี SET50 ESG",
            AmcName = "บลจ.เกียรตินาคินภัทร",
            Category = FundCategory.ThaiESG_Equity,
            BenchmarkSymbol = BenchmarkSymbols.SetEsg,
            TerPct = 0.65m,
            MasterFundTerPct = 0.00m,
            FxPolicy = FxPolicyType.None,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 2,
            HolidayCountries = ["TH"]
        },
        new FundMaster
        {
            FundCode = "K-TNZ-THAIESG",
            SecProjId = "M0755_2566",
            FundNameTh = "กองทุนเปิดเค Target Net Zero หุ้นไทย",
            AmcName = "บลจ.กสิกรไทย",
            Category = FundCategory.ThaiESG_Equity,
            BenchmarkSymbol = BenchmarkSymbols.SetEsg,
            TerPct = 1.18m,
            MasterFundTerPct = 0.00m,
            FxPolicy = FxPolicyType.None,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 2,
            HolidayCountries = ["TH"]
        },
        new FundMaster
        {
            FundCode = "SCBRMS&P500",
            SecProjId = "M0412_2563",
            FundNameTh = "กองทุนเปิดไทยพาณิชย์ หุ้นยูเอส เพื่อการเลี้ยงชีพ (Hedged)",
            AmcName = "บลจ.ไทยพาณิชย์",
            Category = FundCategory.RMF_US,
            BenchmarkSymbol = BenchmarkSymbols.Spx,
            TerPct = 0.80m,
            MasterFundTerPct = 0.03m,
            FxPolicy = FxPolicyType.Hedged,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 3,
            HolidayCountries = ["TH", "US"]
        },
        new FundMaster
        {
            FundCode = "KKP S&P500 RMF-UH",
            SecProjId = "M0519_2564",
            FundNameTh = "กองทุนเปิดเคเคพี เอสแอนด์พี 500 เพื่อการเลี้ยงชีพ ชนิดไม่ป้องกันความเสี่ยงค่าเงิน",
            AmcName = "บลจ.เกียรตินาคินภัทร",
            Category = FundCategory.RMF_US,
            BenchmarkSymbol = BenchmarkSymbols.Spx,
            TerPct = 0.78m,
            MasterFundTerPct = 0.03m,
            FxPolicy = FxPolicyType.Unhedged,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 3,
            HolidayCountries = ["TH", "US"]
        },
        new FundMaster
        {
            FundCode = "K-WORLDXRMF",
            SecProjId = "M0398_2564",
            FundNameTh = "กองทุนเปิดเค หุ้นโลกพาสซีฟ เพื่อการเลี้ยงชีพ (Hedged)",
            AmcName = "บลจ.กสิกรไทย",
            Category = FundCategory.RMF_Global,
            BenchmarkSymbol = BenchmarkSymbols.MsciWorld,
            TerPct = 1.05m,
            MasterFundTerPct = 0.24m,
            FxPolicy = FxPolicyType.Hedged,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 4,
            HolidayCountries = ["TH", "US", "LU"]
        },
        new FundMaster
        {
            FundCode = "KT-WEQ-RMF",
            SecProjId = "M0445_2562",
            FundNameTh = "กองทุนเปิดกรุงไทย หุ้นโลก เพื่อการเลี้ยงชีพ (Unhedged)",
            AmcName = "บลจ.กรุงไทย",
            Category = FundCategory.RMF_Global,
            BenchmarkSymbol = BenchmarkSymbols.MsciWorld,
            TerPct = 0.98m,
            MasterFundTerPct = 0.20m,
            FxPolicy = FxPolicyType.Unhedged,
            RiskLevel = 6,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = 4,
            HolidayCountries = ["TH", "LU"]
        }
    ];

    private static Dictionary<string, NavSeedSpec> GetSeedSeriesProfiles() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["KKP GB THAIESG"] = new(new DateOnly(2023, 12, 11), 10.0000m, 0.031m, 0.016m, 201),
            // Partial history (~2.1 years, launched Oct 2024)
            ["K-ESGSI-THAIESG"] = new(new DateOnly(2024, 10, 15), 10.0000m, 0.033m, 0.014m, 202),
            ["KKP SET50 ESG"] = new(new DateOnly(2023, 12, 11), 10.0000m, 0.048m, 0.115m, 203),
            ["K-TNZ-THAIESG"] = new(new DateOnly(2023, 12, 11), 10.0000m, 0.039m, 0.122m, 204),
            ["SCBRMS&P500"] = new(new DateOnly(2023, 12, 11), 18.5000m, 0.125m, 0.138m, 205),
            ["KKP S&P500 RMF-UH"] = new(new DateOnly(2023, 12, 11), 14.2000m, 0.132m, 0.146m, 206),
            ["K-WORLDXRMF"] = new(new DateOnly(2023, 12, 11), 12.1000m, 0.098m, 0.124m, 207),
            ["KT-WEQ-RMF"] = new(new DateOnly(2023, 12, 11), 15.4000m, 0.104m, 0.131m, 208)
        };

    private static List<NavRecord> GenerateDeterministicNavSeries(string fundCode, NavSeedSpec spec, DateOnly endDate)
    {
        var rng = new Random(spec.Seed);
        var dailyDrift = (double)spec.AnnualDrift / 252.0;
        var dailyVol = (double)spec.AnnualVol / Math.Sqrt(252.0);

        var records = new List<NavRecord>(800);
        var price = (double)spec.StartNav;

        for (var dt = spec.StartDate; dt <= endDate; dt = dt.AddDays(1))
        {
            if (dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            if (records.Count > 0)
            {
                var z = NextStandardNormal(rng);
                var dailyReturn = dailyDrift + (dailyVol * z);
                price = Math.Max(1.0, price * (1.0 + dailyReturn));
            }

            records.Add(NavRecord.Create(fundCode, dt, Math.Round((decimal)price, 4)));
        }

        return records;
    }

    private static List<MarketIndicator> GenerateDeterministicIndicators(
        string symbol,
        DateOnly startDate,
        DateOnly endDate,
        decimal initialPrice,
        decimal annualDrift,
        decimal annualVol,
        int seed)
    {
        var rng = new Random(seed);
        var dailyDrift = (double)annualDrift / 252.0;
        var dailyVol = (double)annualVol / Math.Sqrt(252.0);

        var closes = new List<(DateOnly Date, decimal Close)>(600);
        var price = (double)initialPrice;

        for (var dt = startDate; dt <= endDate; dt = dt.AddDays(1))
        {
            if (dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            if (closes.Count > 0)
            {
                var z = NextStandardNormal(rng);
                price = Math.Max(0.5, price * (1.0 + dailyDrift + (dailyVol * z)));
            }

            closes.Add((dt, Math.Round((decimal)price, 4)));
        }

        var result = new List<MarketIndicator>(closes.Count);
        decimal avgGain = 0m, avgLoss = 0m;
        const int rsiPeriod = 14;

        for (int i = 0; i < closes.Count; i++)
        {
            decimal? sma20 = i >= 19 ? AverageWindow(closes, i, 20) : null;
            decimal? sma200 = i >= 199 ? AverageWindow(closes, i, 200) : null;
            decimal? rsi14 = null;

            if (i > 0)
            {
                var diff = closes[i].Close - closes[i - 1].Close;
                var gain = diff > 0 ? diff : 0m;
                var loss = diff < 0 ? -diff : 0m;

                if (i <= rsiPeriod)
                {
                    avgGain += gain / rsiPeriod;
                    avgLoss += loss / rsiPeriod;
                    if (i == rsiPeriod)
                    {
                        rsi14 = ComputeRsi(avgGain, avgLoss);
                    }
                }
                else
                {
                    avgGain = ((avgGain * (rsiPeriod - 1)) + gain) / rsiPeriod;
                    avgLoss = ((avgLoss * (rsiPeriod - 1)) + loss) / rsiPeriod;
                    rsi14 = ComputeRsi(avgGain, avgLoss);
                }
            }

            result.Add(MarketIndicator.Create(
                symbol,
                closes[i].Date,
                closes[i].Close,
                sma20.HasValue ? Math.Round(sma20.Value, 4) : null,
                sma200.HasValue ? Math.Round(sma200.Value, 4) : null,
                rsi14.HasValue ? Math.Round(rsi14.Value, 2) : null));
        }

        return result;
    }

    private static decimal AverageWindow(IReadOnlyList<(DateOnly Date, decimal Close)> items, int endIndex, int window)
    {
        decimal sum = 0m;
        for (int i = endIndex - window + 1; i <= endIndex; i++)
        {
            sum += items[i].Close;
        }
        return sum / window;
    }

    private static decimal ComputeRsi(decimal avgGain, decimal avgLoss)
    {
        if (avgLoss == 0m) return 100m;
        var rs = avgGain / avgLoss;
        return 100m - (100m / (1m + rs));
    }

    private static double NextStandardNormal(Random rng)
    {
        var u1 = 1.0 - rng.NextDouble();
        var u2 = 1.0 - rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
    }

    private readonly record struct NavSeedSpec(
        DateOnly StartDate,
        decimal StartNav,
        decimal AnnualDrift,
        decimal AnnualVol,
        int Seed);
}
