using System.Globalization;
using System.Text;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Services.Execution;

public sealed class ExecutionPlanExporter : IExecutionPlanExporter
{
    public string ExportPlanToMarkdown(DecemberExecutionPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# แผนการทยอยซื้อกองทุนลดหย่อนภาษี (ปีภาษี {plan.TaxYear})");
        sb.AppendLine();
        sb.AppendLine($"- **วันที่ประเมินแผน:** `{plan.AsOfDate:yyyy-MM-dd}`");
        sb.AppendLine($"- **งบประมาณเป้าหมายรวม:** `{plan.TotalTargetBudgetThb:N2}` บาท");
        sb.AppendLine($"- **ยอดที่ซื้อจริงแล้ว:** `{plan.TotalExecutedAmountThb:N2}` บาท");
        sb.AppendLine($"- **งบคงเหลือที่ต้องซื้อ:** `{plan.TotalRemainingBudgetThb:N2}` บาท");
        sb.AppendLine();

        if (plan.Warnings.Count > 0)
        {
            sb.AppendLine("## คำแจ้งเตือนสำคัญ");
            foreach (var w in plan.Warnings)
            {
                sb.AppendLine($"- ⚠️ {w}");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## ตารางแบ่งไม้ซื้อ (Tranche Execution Checklist)");
        sb.AppendLine();
        sb.AppendLine("| สถานะ | ไม้ที่ | วันที่เป้าหมาย | กองทุน | หมวดหมู่ | ยอดซื้อแนะนำ (บาท) | สัญญาณตลาด | วัน-เวลา Cutoff สุดท้าย |");
        sb.AppendLine("| :---: | :---: | :---: | :--- | :--- | ---: | :---: | :---: |");

        foreach (var item in plan.Tranches)
        {
            sb.AppendLine(
                $"| [ ] | {item.TrancheNo} | {item.TargetDate:yyyy-MM-dd} | **{item.FundCode}** | {item.Category} | " +
                $"{item.PlannedAmountThb:N2} | `{FormatSignalLabel(item.Signal)}` | {item.LastTaxEligibleOrderDate:yyyy-MM-dd} {item.CutoffTime:HH:mm} |");
        }

        return sb.ToString();
    }

    public string ExportPlanToCsv(DecemberExecutionPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("TrancheNo,TargetDate,FundCode,Category,PlannedAmountThb,Signal,LastTaxEligibleOrderDate,CutoffTime,RemainingBusinessDays");

        foreach (var item in plan.Tranches)
        {
            sb.AppendLine(string.Join(",",
                item.TrancheNo.ToString(CultureInfo.InvariantCulture),
                item.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                EscapeCsv(item.FundCode),
                item.Category.ToString(),
                item.PlannedAmountThb.ToString("0.00", CultureInfo.InvariantCulture),
                FormatSignalLabel(item.Signal),
                item.LastTaxEligibleOrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                item.CutoffTime.ToString("HH:mm", CultureInfo.InvariantCulture),
                item.RemainingBusinessDaysToCutoff.ToString(CultureInfo.InvariantCulture)));
        }

        return sb.ToString();
    }

    public byte[] ExportPlanToCsvBytesWithBom(DecemberExecutionPlan plan) =>
        EncodeUtf8WithBom(ExportPlanToCsv(plan));

    public string ExportTaxLotsToCsv(IEnumerable<TaxLot> lots)
    {
        var sb = new StringBuilder();
        sb.AppendLine("TaxYear,PurchaseDate,FundCode,Category,TrancheNo,AmountThb,NavAtPurchase,Units,EligibleSellDate,Status,MaturityRuleNote");

        foreach (var lot in lots)
        {
            sb.AppendLine(string.Join(",",
                lot.TaxYear.ToString(CultureInfo.InvariantCulture),
                lot.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                EscapeCsv(lot.FundCode),
                lot.Category.ToString(),
                lot.TrancheNo?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                lot.AmountThb.ToString("0.00", CultureInfo.InvariantCulture),
                lot.NavAtPurchase?.ToString("0.0000", CultureInfo.InvariantCulture) ?? string.Empty,
                lot.Units?.ToString("0.0000", CultureInfo.InvariantCulture) ?? string.Empty,
                lot.EligibleSellDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                lot.Status.ToString(),
                EscapeCsv(lot.MaturityRuleNote)));
        }

        return sb.ToString();
    }

    public byte[] ExportTaxLotsToCsvBytesWithBom(IEnumerable<TaxLot> lots) =>
        EncodeUtf8WithBom(ExportTaxLotsToCsv(lots));

    private static string FormatSignalLabel(DipActionSignal signal) =>
        signal switch
        {
            DipActionSignal.BuyDip => "BUY DIP",
            DipActionSignal.Scheduled => "SCHEDULED",
            DipActionSignal.Wait => "WAIT",
            DipActionSignal.MandatoryDeadlineOverride => "MANDATORY OVERRIDE",
            _ => signal.ToString()
        };

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
        return value;
    }

    private static byte[] EncodeUtf8WithBom(string content)
    {
        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(content);
        var combined = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, combined, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, combined, preamble.Length, body.Length);
        return combined;
    }
}
