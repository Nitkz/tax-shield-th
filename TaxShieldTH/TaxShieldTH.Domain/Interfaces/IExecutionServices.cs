using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.Domain.Interfaces;

public interface ICutoffAndMaturityService
{
    Task<FundCutoffSchedule> EvaluateCutoffAsync(
        FundMaster fund,
        int taxYear,
        DateTimeOffset asOfNow,
        CancellationToken ct = default);

    MaturityCalculationResult CalculateEligibleSellDate(
        FundCategory category,
        DateOnly purchaseDate,
        TaxProfile profile);

    Task<TaxLot> RecordExecutionAsync(
        RecordPurchaseRequest request,
        CancellationToken ct = default);

    Task<TaxLot?> UpdateExecutedLotNavAsync(
        Guid lotId,
        decimal navAtPurchase,
        CancellationToken ct = default);
}

public interface IDipSignalEvaluator
{
    DipSignalEvaluation Evaluate(
        FundMaster fund,
        MarketIndicator? benchmarkLatest,
        FundCutoffSchedule cutoff);
}

public interface ITranchePlannerService
{
    Task<DecemberExecutionPlan> BuildDecemberPlanAsync(
        DateTimeOffset? asOfNow = null,
        int trancheCount = 4,
        IReadOnlyList<FundAllocationTarget>? customAllocations = null,
        CancellationToken ct = default);

    IReadOnlyList<TrancheItem> RebalanceRemainingTranches(
        decimal targetBudgetThb,
        decimal totalExecutedAmountThb,
        IReadOnlyList<TrancheItem> unexecutedTranches);
}

public interface IExecutionPlanExporter
{
    string ExportPlanToMarkdown(DecemberExecutionPlan plan);
    string ExportPlanToCsv(DecemberExecutionPlan plan);
    byte[] ExportPlanToCsvBytesWithBom(DecemberExecutionPlan plan);
    string ExportTaxLotsToCsv(IEnumerable<TaxLot> lots);
    byte[] ExportTaxLotsToCsvBytesWithBom(IEnumerable<TaxLot> lots);
}
