using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Scoring;

public sealed class FundScoringEngine : IFundScoringEngine
{
    public const string FxRecommendHedged = "Hedged";
    public const string FxRecommendUnhedged = "Unhedged";
    public const string FxRecommendDynamic = "Dynamic / Split 50:50";
    public const decimal FxDeviationThresholdPct = 1.50m;

    public static (decimal Multiplier, string StatusBadge, bool IsPartial) ResolveHistoryPenalty(int dataDaysCount) =>
        dataDaysCount switch
        {
            >= 700 => (1.00m, "Full History (3Y)", false),
            >= 378 => (0.90m, "Partial History (< 3Y)", true),
            >= 120 => (0.80m, "Short History (< 1.5Y)", true),
            _ => (0.00m, "Insufficient Data", true)
        };

    public FxMacroSignal EvaluateFxSignal(MarketIndicator? latestUsdThb)
    {
        if (latestUsdThb is null || latestUsdThb.Close <= 0m || latestUsdThb.Sma200 is null or <= 0m)
        {
            return new FxMacroSignal(
                UsdThbClose: latestUsdThb?.Close ?? 0m,
                UsdThbSma200: latestUsdThb?.Sma200 ?? 0m,
                DeviationFromSma200Pct: 0m,
                RecommendedPolicy: FxRecommendDynamic,
                SummaryTh: "ข้อมูล SMA200 ของ USD/THB ยังไม่ครบ แนะนำกระจายความเสี่ยงแบบ Dynamic หรือแบ่ง 50:50");
        }

        var close = latestUsdThb.Close;
        var sma200 = latestUsdThb.Sma200.Value;
        var devPct = Math.Round(((close - sma200) / sma200) * 100m, 2);

        if (devPct > FxDeviationThresholdPct)
        {
            return new FxMacroSignal(
                close,
                sma200,
                devPct,
                FxRecommendHedged,
                $"เงินบาทอ่อนค่ากว่า SMA200 (+{devPct:0.00}%) แนะนำกองทุนป้องกันความเสี่ยงค่าเงิน (Hedged)");
        }

        if (devPct < -FxDeviationThresholdPct)
        {
            return new FxMacroSignal(
                close,
                sma200,
                devPct,
                FxRecommendUnhedged,
                $"เงินบาทแข็งค่ากว่า SMA200 ({devPct:0.00}%) แนะนำกองทุนไม่ป้องกันความเสี่ยงค่าเงิน (Unhedged)");
        }

        return new FxMacroSignal(
            close,
            sma200,
            devPct,
            FxRecommendDynamic,
            $"เงินบาทแกว่งตัวใกล้ SMA200 ({devPct:+0.00;-0.00;0.00}%) แนะนำกองทุน Dynamic หรือแบ่งสัดส่วน 50:50");
    }

    public FundScore ScoreFund(
        FundMaster fund,
        QuantMetricsResult quant,
        decimal taxCushionPct,
        FxMacroSignal fxSignal,
        DateTimeOffset evaluatedAt)
    {
        var clampedCushion = Math.Clamp(taxCushionPct, 0m, 50m);
        var totalFeeDrag = fund.TotalFeeDragPct;
        var penalty = ResolveHistoryPenalty(quant.DataDaysCount);

        if (!quant.HasSufficientData || penalty.Multiplier <= 0m)
        {
            var feeOnlyRaw = fund.IsThaiEsg
                ? ScoreThaiEsgFee(fund.Category, totalFeeDrag)
                : LinearScale(totalFeeDrag, worstValue: 2.25m, bestValue: 0.75m, maxPoints: 35m);

            return new FundScore
            {
                FundCode = fund.FundCode,
                EvaluatedAt = evaluatedAt,
                DataDaysCount = quant.DataDaysCount,
                IsPartialHistory = true,
                HistoryStatusBadge = penalty.StatusBadge,
                HistoryPenaltyMultiplier = 0.00m,
                HasLowLiquidityWarning = quant.HasLowLiquidityWarning,
                TotalFeeDragPct = totalFeeDrag,
                TaxCushionPct = clampedCushion,
                FeeScore = Math.Round(feeOnlyRaw, 2),
                RawScore = Math.Round(feeOnlyRaw, 2),
                FinalScore = 0.00m,
                FxRecommendation = fund.IsThaiEsg ? "N/A (THB)" : fxSignal.RecommendedPolicy,
                RationaleSummary = $"Insufficient Data: ข้อมูล NAV มีเพียง {quant.DataDaysCount} วันทำการ (< 120 วัน) คูณ Penalty 0.00x"
            };
        }

        var effectiveCagr5Y = EstimateFundEffectiveCagr5Y(quant.AnnualizedReturnPct, clampedCushion);

        return fund.IsThaiEsg
            ? BuildThaiEsgScore(fund, quant, penalty, clampedCushion, effectiveCagr5Y, evaluatedAt)
            : BuildForeignRmfScore(fund, quant, penalty, clampedCushion, fxSignal, effectiveCagr5Y, evaluatedAt);
    }

    private static FundScore BuildThaiEsgScore(
        FundMaster fund,
        QuantMetricsResult quant,
        (decimal Multiplier, string StatusBadge, bool IsPartial) penalty,
        decimal taxCushionPct,
        decimal effectiveCagr5Y,
        DateTimeOffset evaluatedAt)
    {
        var totalFee = fund.TotalFeeDragPct;
        var feeScore = ScoreThaiEsgFee(fund.Category, totalFee);

        var safetyMargin = taxCushionPct - quant.MaxDrawdownPct;
        decimal safetyScore;
        if (safetyMargin >= 10m)
        {
            safetyScore = 40m;
        }
        else if (safetyMargin >= 0m)
        {
            safetyScore = 20m + ((safetyMargin / 10m) * 20m);
        }
        else if (safetyMargin >= -15m)
        {
            safetyScore = ((safetyMargin + 15m) / 15m) * 20m;
        }
        else
        {
            safetyScore = 0m;
        }

        var sharpeScore = LinearScale(quant.SharpeRatio, worstValue: -0.50m, bestValue: 1.50m, maxPoints: 30m);

        var feeRounded = Math.Round(feeScore, 2);
        var safetyRounded = Math.Round(safetyScore, 2);
        var sharpeRounded = Math.Round(sharpeScore, 2);
        var rawScore = Math.Clamp(Math.Round(feeRounded + safetyRounded + sharpeRounded, 2), 0m, 100m);
        var finalScore = Math.Clamp(Math.Round(rawScore * penalty.Multiplier, 2), 0m, 100m);

        var penaltyNote = penalty.Multiplier < 1.00m
            ? $" [{penalty.StatusBadge}: คะแนนดิบ {rawScore:0.0} x {penalty.Multiplier:0.00} = {finalScore:0.0}]"
            : string.Empty;

        var rationale =
            $"Thai ESG{penaltyNote}: ค่าธรรมเนียม {totalFee:0.00}% ({feeRounded:0.0}/30), " +
            $"MaxDD {quant.MaxDrawdownPct:0.00}% เทียบเกราะภาษี {taxCushionPct:0.00}% ({safetyRounded:0.0}/40), " +
            $"Sharpe {quant.SharpeRatio:0.00} ({sharpeRounded:0.0}/30)";

        return new FundScore
        {
            FundCode = fund.FundCode,
            EvaluatedAt = evaluatedAt,
            DataDaysCount = quant.DataDaysCount,
            IsPartialHistory = penalty.IsPartial || quant.IsPartialHistory,
            HistoryStatusBadge = penalty.StatusBadge,
            HistoryPenaltyMultiplier = penalty.Multiplier,
            HasLowLiquidityWarning = quant.HasLowLiquidityWarning,
            AnnualizedReturn3Y = quant.AnnualizedReturnPct,
            Volatility3Y = quant.AnnualizedVolatilityPct,
            MaxDrawdown3Y = quant.MaxDrawdownPct,
            SharpeRatio3Y = quant.SharpeRatio,
            TotalFeeDragPct = totalFee,
            TaxCushionPct = taxCushionPct,
            EffectiveCagr5Y = effectiveCagr5Y,
            FeeScore = feeRounded,
            SafetyOrEfficiencyScore = safetyRounded,
            RiskOrFxBonusScore = sharpeRounded,
            RawScore = rawScore,
            FinalScore = finalScore,
            FxRecommendation = "N/A (THB)",
            RationaleSummary = rationale
        };
    }

    private static FundScore BuildForeignRmfScore(
        FundMaster fund,
        QuantMetricsResult quant,
        (decimal Multiplier, string StatusBadge, bool IsPartial) penalty,
        decimal taxCushionPct,
        FxMacroSignal fxSignal,
        decimal effectiveCagr5Y,
        DateTimeOffset evaluatedAt)
    {
        var totalFeeDrag = fund.TotalFeeDragPct;
        var feeScore = LinearScale(totalFeeDrag, worstValue: 2.25m, bestValue: 0.75m, maxPoints: 35m);
        var efficiencyScore = LinearScale(quant.SharpeRatio, worstValue: -0.25m, bestValue: 1.50m, maxPoints: 40m);
        var fxBonus = ScoreFxAlignment(fund.FxPolicy, fxSignal.RecommendedPolicy);

        var feeRounded = Math.Round(feeScore, 2);
        var effRounded = Math.Round(efficiencyScore, 2);
        var fxRounded = Math.Round(fxBonus, 2);
        var rawScore = Math.Clamp(Math.Round(feeRounded + effRounded + fxRounded, 2), 0m, 100m);
        var finalScore = Math.Clamp(Math.Round(rawScore * penalty.Multiplier, 2), 0m, 100m);

        var penaltyNote = penalty.Multiplier < 1.00m
            ? $" [{penalty.StatusBadge}: คะแนนดิบ {rawScore:0.0} x {penalty.Multiplier:0.00} = {finalScore:0.0}]"
            : string.Empty;

        var rationale =
            $"Foreign RMF{penaltyNote}: ค่าธรรมเนียมรวม {totalFeeDrag:0.00}% ({feeRounded:0.0}/35), " +
            $"Sharpe {quant.SharpeRatio:0.00} ({effRounded:0.0}/40), " +
            $"นโยบาย FX ({fund.FxPolicy}) เทียบสัญญาณ {fxSignal.RecommendedPolicy} ({fxRounded:0.0}/25)";

        return new FundScore
        {
            FundCode = fund.FundCode,
            EvaluatedAt = evaluatedAt,
            DataDaysCount = quant.DataDaysCount,
            IsPartialHistory = penalty.IsPartial || quant.IsPartialHistory,
            HistoryStatusBadge = penalty.StatusBadge,
            HistoryPenaltyMultiplier = penalty.Multiplier,
            HasLowLiquidityWarning = quant.HasLowLiquidityWarning,
            AnnualizedReturn3Y = quant.AnnualizedReturnPct,
            Volatility3Y = quant.AnnualizedVolatilityPct,
            MaxDrawdown3Y = quant.MaxDrawdownPct,
            SharpeRatio3Y = quant.SharpeRatio,
            TotalFeeDragPct = totalFeeDrag,
            TaxCushionPct = taxCushionPct,
            EffectiveCagr5Y = effectiveCagr5Y,
            FeeScore = feeRounded,
            SafetyOrEfficiencyScore = effRounded,
            RiskOrFxBonusScore = fxRounded,
            RawScore = rawScore,
            FinalScore = finalScore,
            FxRecommendation = fxSignal.RecommendedPolicy,
            RationaleSummary = rationale
        };
    }

    private static decimal ScoreThaiEsgFee(FundCategory category, decimal totalFeePct) =>
        category == FundCategory.ThaiESG_Bond
            ? LinearScale(totalFeePct, worstValue: 1.00m, bestValue: 0.35m, maxPoints: 30m)
            : LinearScale(totalFeePct, worstValue: 1.80m, bestValue: 0.65m, maxPoints: 30m);

    private static decimal ScoreFxAlignment(FxPolicyType fundPolicy, string recommendedPolicy)
    {
        if (recommendedPolicy == FxRecommendHedged)
        {
            return fundPolicy switch
            {
                FxPolicyType.Hedged => 25m,
                FxPolicyType.Dynamic => 18m,
                FxPolicyType.Unhedged => 8m,
                _ => 12m
            };
        }

        if (recommendedPolicy == FxRecommendUnhedged)
        {
            return fundPolicy switch
            {
                FxPolicyType.Unhedged => 25m,
                FxPolicyType.Dynamic => 18m,
                FxPolicyType.Hedged => 10m,
                _ => 12m
            };
        }

        return fundPolicy switch
        {
            FxPolicyType.Dynamic => 25m,
            FxPolicyType.Hedged => 20m,
            FxPolicyType.Unhedged => 20m,
            _ => 15m
        };
    }

    private static decimal EstimateFundEffectiveCagr5Y(decimal historicalAnnualReturnPct, decimal taxCushionPct)
    {
        var clampedAnnualRate = (double)Math.Clamp(historicalAnnualReturnPct, -10m, 18m) / 100.0;
        var effectiveCostRatio = 1.0 - ((double)Math.Clamp(taxCushionPct, 0m, 50m) / 100.0);
        if (effectiveCostRatio <= 0.0) return 0m;

        var fvPerUnit = Math.Pow(1.0 + clampedAnnualRate, 5);
        var effCagr = (Math.Pow(fvPerUnit / effectiveCostRatio, 1.0 / 5.0) - 1.0) * 100.0;
        return Math.Round((decimal)effCagr, 2);
    }

    public static decimal LinearScale(decimal value, decimal worstValue, decimal bestValue, decimal maxPoints)
    {
        if (maxPoints <= 0m || bestValue == worstValue) return 0m;

        decimal ratio;
        if (bestValue > worstValue)
        {
            ratio = (value - worstValue) / (bestValue - worstValue);
        }
        else
        {
            ratio = (worstValue - value) / (worstValue - bestValue);
        }

        return Math.Clamp(ratio, 0m, 1m) * maxPoints;
    }
}
