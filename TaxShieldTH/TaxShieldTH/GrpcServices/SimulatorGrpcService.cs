using System.Globalization;
using Grpc.Core;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.GrpcServices;

public sealed class SimulatorGrpcService(
    ITaxProfileRepository taxProfileRepository,
    ITaxShieldCalculator taxShieldCalculator,
    IFundRankingOrchestrator fundRankingOrchestrator) : SimulatorGrpc.SimulatorGrpcBase
{
    public override async Task<ProfileAndSimulationResponse> GetProfileAndSimulate(
        GetProfileRequest request,
        ServerCallContext context)
    {
        var taxYear = request.TaxYear > 0 ? request.TaxYear : 2569;
        var profile = await taxProfileRepository.GetActiveProfileAsync(taxYear, context.CancellationToken);
        var sim = taxShieldCalculator.Simulate(profile);

        return new ProfileAndSimulationResponse
        {
            Profile = MapProfile(profile),
            Simulation = MapSimulation(sim)
        };
    }

    public override async Task<SimulationResultDto> RunSimulation(
        RunSimulationRequest request,
        ServerCallContext context)
    {
        var taxYear = request.TaxYear > 0 ? request.TaxYear : 2569;
        var profile = await taxProfileRepository.GetActiveProfileAsync(taxYear, context.CancellationToken);

        var input = new SimulationInput
        {
            Budget = (decimal)request.Budget,
            EsgSharePct = (decimal)request.EsgSharePct,
            ExpectedEsgGrossReturnPct = (decimal)request.ExpectedEsgGrossReturnPct,
            ExpectedRmfGrossReturnPct = (decimal)request.ExpectedRmfGrossReturnPct,
            AvgEsgFeeDragPct = (decimal)request.AvgEsgFeeDragPct,
            AvgRmfFeeDragPct = (decimal)request.AvgRmfFeeDragPct
        };

        var sim = taxShieldCalculator.Simulate(profile, input);
        return MapSimulation(sim);
    }

    public override async Task<ProfileAndSimulationResponse> SaveProfile(
        SaveProfileRequest request,
        ServerCallContext context)
    {
        var dto = request.Profile ?? throw new RpcException(new Status(StatusCode.InvalidArgument, "Profile is required"));
        var taxYear = dto.TaxYear > 0 ? dto.TaxYear : 2569;

        var existing = await taxProfileRepository.GetActiveProfileAsync(taxYear, context.CancellationToken);
        var updated = existing with
        {
            TaxYear = taxYear,
            NetIncomeBeforeDeduction = dto.NetIncomeBeforeDeduction > 0 ? Math.Round((decimal)dto.NetIncomeBeforeDeduction, 2) : existing.NetIncomeBeforeDeduction,
            TargetBudget = Math.Round((decimal)dto.TargetBudget, 2),
            EsgSharePct = Math.Clamp(Math.Round((decimal)dto.EsgSharePct, 2), 0m, 100m),
            BirthDate = TryParseIsoDate(dto.BirthDateIso),
            FirstRmfPurchaseDate = TryParseIsoDate(dto.FirstRmfPurchaseDateIso)
        };

        await taxProfileRepository.UpsertProfileAsync(updated, context.CancellationToken);
        await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: context.CancellationToken);

        var sim = taxShieldCalculator.Simulate(updated);
        return new ProfileAndSimulationResponse
        {
            Profile = MapProfile(updated),
            Simulation = MapSimulation(sim)
        };
    }

    private static DateOnly? TryParseIsoDate(string? iso) =>
        !string.IsNullOrWhiteSpace(iso) &&
        DateOnly.TryParseExact(iso.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;

    private static TaxProfileDto MapProfile(TaxProfile p) => new()
    {
        TaxYear = p.TaxYear,
        NetIncomeBeforeDeduction = (double)p.NetIncomeBeforeDeduction,
        TargetBudget = (double)p.TargetBudget,
        BaseBracketCap = (double)p.BaseBracketCap,
        BaseBracketRate = (double)p.BaseBracketRate,
        OverflowBracketRate = (double)p.OverflowBracketRate,
        EsgSharePct = (double)p.EsgSharePct,
        BirthDateIso = p.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
        FirstRmfPurchaseDateIso = p.FirstRmfPurchaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty
    };

    private static SimulationResultDto MapSimulation(TaxShieldSimulationResult s)
    {
        var dto = new SimulationResultDto
        {
            Budget = (double)s.Budget,
            EsgAllocated = (double)s.EsgAllocated,
            RmfAllocated = (double)s.RmfAllocated,
            BaseBracketPortion = (double)s.BaseBracketPortion,
            OverflowBracketPortion = (double)s.OverflowBracketPortion,
            TaxSavedBase = (double)s.TaxSavedBase,
            TaxSavedOverflow = (double)s.TaxSavedOverflow,
            TaxSavedTotal = (double)s.TaxSavedTotal,
            EffectiveCost = (double)s.EffectiveCost,
            TaxCushionPct = (double)s.TaxCushionPct,
            FutureValue5Y = (double)s.FutureValue5Y,
            EffectiveCagr5Y = (double)s.EffectiveCagr5Y,
            NominalCagr5Y = (double)s.NominalCagr5Y
        };

        dto.YearlyRows.AddRange(s.YearlyRows.Select(r => new YearlyProjectionRowDto
        {
            Year = r.Year,
            EsgValue = (double)r.EsgValue,
            RmfValue = (double)r.RmfValue,
            TotalPortfolioValue = (double)r.TotalPortfolioValue,
            EffectiveCostBaseline = (double)r.EffectiveCostBaseline,
            NetGainWithTaxShield = (double)r.NetGainWithTaxShield
        }));

        dto.Warnings.AddRange(s.Warnings);
        return dto;
    }
}
