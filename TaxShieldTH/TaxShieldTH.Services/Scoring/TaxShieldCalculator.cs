using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Scoring;

public sealed class TaxShieldCalculator : ITaxShieldCalculator
{
    public const decimal LegalThaiEsgMaxCap = 300_000m;
    public const decimal LegalRmfMaxCap = 500_000m;
    public const decimal LegalIncomeRatioCap = 0.30m;

    public decimal CalculateTaxSaved(decimal budget, TaxProfile profile)
    {
        if (budget <= 0m) return 0m;

        var cap = Math.Max(0m, profile.BaseBracketCap);
        var basePortion = Math.Min(budget, cap);
        var overflowPortion = Math.Max(0m, budget - cap);

        var saved = (basePortion * profile.BaseBracketRate) + (overflowPortion * profile.OverflowBracketRate);
        return Math.Round(saved, 2);
    }

    public decimal CalculateTaxCushionPct(decimal budget, TaxProfile profile)
    {
        if (budget <= 0m) return 0m;
        var saved = CalculateTaxSaved(budget, profile);
        return Math.Round((saved / budget) * 100m, 2);
    }

    public TaxShieldSimulationResult Simulate(TaxProfile profile, SimulationInput? customInput = null)
    {
        var input = customInput ?? new SimulationInput
        {
            Budget = profile.TargetBudget,
            EsgSharePct = profile.EsgSharePct
        };

        var budget = Math.Max(0m, input.Budget);
        var esgShare = Math.Clamp(input.EsgSharePct, 0m, 100m);

        var esgAllocated = Math.Round(budget * (esgShare / 100m), 2);
        var rmfAllocated = Math.Round(budget - esgAllocated, 2);

        var cap = Math.Max(0m, profile.BaseBracketCap);
        var basePortion = Math.Min(budget, cap);
        var overflowPortion = Math.Max(0m, budget - cap);

        var taxSavedBase = Math.Round(basePortion * profile.BaseBracketRate, 2);
        var taxSavedOverflow = Math.Round(overflowPortion * profile.OverflowBracketRate, 2);
        var taxSavedTotal = taxSavedBase + taxSavedOverflow;

        var effectiveCost = Math.Max(0m, budget - taxSavedTotal);
        var taxCushionPct = budget > 0m ? Math.Round((taxSavedTotal / budget) * 100m, 2) : 0m;

        var esgNetRate = (double)(input.ExpectedEsgGrossReturnPct - input.AvgEsgFeeDragPct) / 100.0;
        var rmfNetRate = (double)(input.ExpectedRmfGrossReturnPct - input.AvgRmfFeeDragPct) / 100.0;

        var rows = new List<YearlyProjectionRow>(6);
        for (int year = 0; year <= 5; year++)
        {
            var esgVal = Math.Round((decimal)((double)esgAllocated * Math.Pow(1.0 + esgNetRate, year)), 2);
            var rmfVal = Math.Round((decimal)((double)rmfAllocated * Math.Pow(1.0 + rmfNetRate, year)), 2);
            var totalVal = esgVal + rmfVal;
            var netGainWithShield = totalVal - effectiveCost;

            rows.Add(new YearlyProjectionRow(
                Year: year,
                EsgValue: esgVal,
                RmfValue: rmfVal,
                TotalPortfolioValue: totalVal,
                EffectiveCostBaseline: effectiveCost,
                NetGainWithTaxShield: netGainWithShield));
        }

        var fv5Y = rows[5].TotalPortfolioValue;
        var effectiveCagr5Y = ComputeCagrPct(effectiveCost, fv5Y, years: 5);
        var nominalCagr5Y = ComputeCagrPct(budget, fv5Y, years: 5);

        var warnings = EvaluateLegalGuardrails(profile, esgAllocated, rmfAllocated);

        return new TaxShieldSimulationResult(
            Budget: budget,
            EsgAllocated: esgAllocated,
            RmfAllocated: rmfAllocated,
            BaseBracketPortion: basePortion,
            OverflowBracketPortion: overflowPortion,
            TaxSavedBase: taxSavedBase,
            TaxSavedOverflow: taxSavedOverflow,
            TaxSavedTotal: taxSavedTotal,
            EffectiveCost: effectiveCost,
            TaxCushionPct: taxCushionPct,
            FutureValue5Y: fv5Y,
            EffectiveCagr5Y: effectiveCagr5Y,
            NominalCagr5Y: nominalCagr5Y,
            YearlyRows: rows,
            Warnings: warnings);
    }

    private static decimal ComputeCagrPct(decimal initialCost, decimal finalValue, int years)
    {
        if (initialCost <= 0m || finalValue <= 0m || years <= 0) return 0m;
        var ratio = (double)(finalValue / initialCost);
        var cagr = (Math.Pow(ratio, 1.0 / years) - 1.0) * 100.0;
        return Math.Round((decimal)cagr, 2);
    }

    private static List<string> EvaluateLegalGuardrails(TaxProfile profile, decimal esgAllocated, decimal rmfAllocated)
    {
        var warnings = new List<string>();
        var incomeLimit = profile.NetIncomeBeforeDeduction > 0m
            ? Math.Round(profile.NetIncomeBeforeDeduction * LegalIncomeRatioCap, 2)
            : decimal.MaxValue;

        var maxAllowedEsg = Math.Min(LegalThaiEsgMaxCap, incomeLimit);
        if (esgAllocated > maxAllowedEsg)
        {
            warnings.Add($"ยอดจัดสรร Thai ESG ({esgAllocated:N0} บาท) เกินเพดานลดหย่อนตามกฎหมาย ({maxAllowedEsg:N0} บาท)");
        }

        var maxAllowedRmf = Math.Min(LegalRmfMaxCap, incomeLimit);
        if (rmfAllocated > maxAllowedRmf)
        {
            warnings.Add($"ยอดจัดสรร RMF ({rmfAllocated:N0} บาท) เกินเพดานลดหย่อนตามกฎหมาย ({maxAllowedRmf:N0} บาท)");
        }

        return warnings;
    }
}
