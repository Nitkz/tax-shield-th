using System.Globalization;
using Grpc.Core;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.GrpcServices;

public sealed class ExecutionVaultGrpcService(
    ITranchePlannerService tranchePlannerService,
    ICutoffAndMaturityService cutoffAndMaturityService,
    IExecutionPlanExporter executionPlanExporter,
    IMarketIndicatorRepository marketIndicatorRepository,
    ITaxLotRepository taxLotRepository,
    ITaxProfileRepository taxProfileRepository,
    IFundMasterRepository fundMasterRepository,
    ITaxShieldCalculator taxShieldCalculator) : ExecutionVaultGrpc.ExecutionVaultGrpcBase
{
    public override async Task<DecemberPlanResponse> GetDecemberPlan(
        GetDecemberPlanRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var trancheCount = request.TrancheCount > 0 ? request.TrancheCount : 4;
        var plan = await tranchePlannerService.BuildDecemberPlanAsync(trancheCount: trancheCount, ct: ct);

        var resp = new DecemberPlanResponse
        {
            TaxYear = plan.TaxYear,
            AsOfDateIso = plan.AsOfDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TotalTargetBudgetThb = (double)plan.TotalTargetBudgetThb,
            TotalExecutedAmountThb = (double)plan.TotalExecutedAmountThb,
            TotalRemainingBudgetThb = (double)plan.TotalRemainingBudgetThb,
            TrancheCount = plan.TrancheCount,
            PlanMarkdown = executionPlanExporter.ExportPlanToMarkdown(plan),
            PlanCsv = executionPlanExporter.ExportPlanToCsv(plan)
        };

        foreach (var sym in new[] { BenchmarkSymbols.Spx, BenchmarkSymbols.MsciWorld, BenchmarkSymbols.SetEsg, BenchmarkSymbols.UsdThb })
        {
            var latest = await marketIndicatorRepository.GetLatestAsync(sym, ct);
            resp.MarketRadar.Add(latest is null
                ? new MarketRadarItemDto { Symbol = sym, HasData = false }
                : new MarketRadarItemDto
                {
                    Symbol = sym,
                    DateIso = latest.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Close = (double)latest.Close,
                    Sma20 = (double)(latest.Sma20 ?? 0m),
                    Sma200 = (double)(latest.Sma200 ?? 0m),
                    Rsi14 = (double)(latest.Rsi14 ?? 50m),
                    HasData = true
                });
        }

        resp.Tranches.AddRange(plan.Tranches.Select(t => new TrancheItemDto
        {
            TrancheNo = t.TrancheNo,
            TargetDateIso = t.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            FundCode = t.FundCode,
            Category = t.Category.ToString(),
            PlannedAmountThb = (double)t.PlannedAmountThb,
            DipSignalCode = (int)t.Signal,
            SignalReasonTh = t.SignalReasonTh,
            LastTaxEligibleOrderDateIso = t.LastTaxEligibleOrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            CutoffTimeIso = t.CutoffTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            CutoffAlertCode = (int)t.CutoffAlert,
            RemainingBusinessDays = t.RemainingBusinessDaysToCutoff
        }));

        resp.Warnings.AddRange(plan.Warnings);
        return resp;
    }

    public override async Task<TaxLotDto> RecordPurchase(
        RecordPurchaseGrpcRequest request,
        ServerCallContext context)
    {
        if (!DateOnly.TryParseExact(request.PurchaseDateIso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var purchaseDate))
        {
            purchaseDate = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        }

        var domainReq = new RecordPurchaseRequest
        {
            TaxYear = request.TaxYear > 0 ? request.TaxYear : 2569,
            FundCode = request.FundCode,
            PurchaseDate = purchaseDate,
            AmountThb = (decimal)request.AmountThb,
            NavAtPurchase = request.HasNavAtPurchase && request.NavAtPurchase > 0 ? (decimal)request.NavAtPurchase : null,
            TrancheNo = request.TrancheNo > 0 ? request.TrancheNo : null
        };

        var created = await cutoffAndMaturityService.RecordExecutionAsync(domainReq, context.CancellationToken);
        return MapTaxLot(created);
    }

    public override async Task<TaxVaultResponse> GetTaxVault(
        GetTaxVaultRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var taxYear = request.TaxYear > 0 ? request.TaxYear : 2569;
        var profile = await taxProfileRepository.GetActiveProfileAsync(taxYear, ct);
        var executedLots = await taxLotRepository.GetByStatusAsync(TaxLotStatus.Executed, taxYear, ct);
        var funds = await fundMasterRepository.GetAllAsync(ct);

        var totalInvested = executedLots.Sum(l => l.AmountThb);
        var lockedTaxSaved = taxShieldCalculator.CalculateTaxSaved(totalInvested, profile);
        var earliestUnlock = executedLots.Count > 0
            ? executedLots.Min(l => l.EligibleSellDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "-";

        var resp = new TaxVaultResponse
        {
            TaxYear = taxYear,
            TotalInvestedThb = (double)totalInvested,
            EstimatedTaxSavedLockedThb = (double)lockedTaxSaved,
            ExecutedLotCount = executedLots.Count,
            EarliestUnlockDateIso = earliestUnlock,
            LotsCsv = executionPlanExporter.ExportTaxLotsToCsv(executedLots),
            MissingBirthDateWarning = !profile.BirthDate.HasValue
        };

        resp.Lots.AddRange(executedLots.Select(MapTaxLot));
        resp.AvailableFundCodes.AddRange(funds.Select(f => f.FundCode));
        return resp;
    }

    public override async Task<TaxLotDto> UpdateTaxLotNav(
        UpdateTaxLotNavRequest request,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.LotId, out var id))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid Lot ID"));
        }

        var updated = await cutoffAndMaturityService.UpdateExecutedLotNavAsync(
            id,
            (decimal)request.NavAtPurchase,
            context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "TaxLot not found"));

        return MapTaxLot(updated);
    }

    public override async Task<DeleteTaxLotResponse> DeleteTaxLot(
        DeleteTaxLotRequest request,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.LotId, out var id))
        {
            return new DeleteTaxLotResponse { Deleted = false };
        }

        var deleted = await taxLotRepository.DeleteAsync(id, context.CancellationToken);
        return new DeleteTaxLotResponse { Deleted = deleted };
    }

    private static TaxLotDto MapTaxLot(TaxLot lot)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var daysLeft = Math.Max(0, lot.EligibleSellDate.DayNumber - today.DayNumber);
        var isThaiEsg = lot.Category is FundCategory.ThaiESG_Bond or FundCategory.ThaiESG_Equity;

        return new TaxLotDto
        {
            Id = lot.Id.ToString(),
            TaxYear = lot.TaxYear,
            FundCode = lot.FundCode,
            Category = lot.Category.ToString(),
            IsThaiEsg = isThaiEsg,
            TrancheNo = lot.TrancheNo ?? 0,
            PurchaseDateIso = lot.PurchaseDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            AmountThb = (double)lot.AmountThb,
            HasNav = lot.NavAtPurchase.HasValue,
            NavAtPurchase = (double)(lot.NavAtPurchase ?? 0m),
            Units = (double)(lot.Units ?? 0m),
            EligibleSellDateIso = lot.EligibleSellDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            MaturityRuleNote = lot.MaturityRuleNote,
            DaysUntilEligible = daysLeft
        };
    }
}
