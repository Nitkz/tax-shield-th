using System.Globalization;
using Grpc.Core;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Domain.Entities;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.GrpcServices;

public sealed class FundScreenerGrpcService(
    IFundMasterRepository fundMasterRepository,
    IFundScoreRepository fundScoreRepository,
    INavRecordRepository navRecordRepository,
    IMarketIndicatorRepository marketIndicatorRepository,
    IFundScoringEngine fundScoringEngine,
    IFundRankingOrchestrator fundRankingOrchestrator) : FundScreenerGrpc.FundScreenerGrpcBase
{
    public override async Task<ScreenerSnapshotResponse> GetScreenerSnapshot(
        GetScreenerRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var funds = await fundMasterRepository.GetAllAsync(ct);
        var scores = await fundScoreRepository.GetAllAsync(ct);

        if (scores.Count == 0 && funds.Count > 0)
        {
            scores = await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);
        }

        var scoreMap = scores.ToDictionary(s => s.FundCode, StringComparer.OrdinalIgnoreCase);
        var latestFx = await marketIndicatorRepository.GetLatestAsync(BenchmarkSymbols.UsdThb, ct);
        var fxSignal = fundScoringEngine.EvaluateFxSignal(latestFx);

        var resp = new ScreenerSnapshotResponse
        {
            FxSignal = new FxMacroSignalDto
            {
                UsdThbClose = (double)fxSignal.UsdThbClose,
                UsdThbSma200 = (double)fxSignal.UsdThbSma200,
                DeviationFromSma200Pct = (double)fxSignal.DeviationFromSma200Pct,
                RecommendedPolicy = fxSignal.RecommendedPolicy,
                SummaryTh = fxSignal.SummaryTh
            }
        };

        var items = funds
            .Select(f => MapRankedItem(f, scoreMap.GetValueOrDefault(f.FundCode)))
            .OrderByDescending(i => i.FinalScore)
            .ThenBy(i => i.TotalFeeDragPct);

        resp.Funds.AddRange(items);
        return resp;
    }

    public override async Task<FundDetailResponse> GetFundDetail(
        GetFundDetailRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var fund = await fundMasterRepository.GetByCodeAsync(request.FundCode, ct)
            ?? throw new RpcException(new Status(StatusCode.NotFound, $"ไม่พบกองทุน {request.FundCode}"));

        var score = await fundScoreRepository.GetByFundCodeAsync(fund.FundCode, ct);
        var navs = await navRecordRepository.GetRangeAsync(fund.FundCode, ct: ct);

        var resp = new FundDetailResponse
        {
            Fund = MapRankedItem(fund, score),
            SecProjId = fund.SecProjId ?? string.Empty,
            PolicyDesc = fund.PolicyDesc ?? string.Empty,
            InvestmentPolicyDesc = fund.InvestmentPolicyDesc ?? string.Empty,
            ManagementStyle = fund.ManagementStyle ?? string.Empty,
            FeederMasterFundName = fund.FeederMasterFundName ?? string.Empty,
            FeederCountry = fund.FeederCountry ?? string.Empty,
            FxPolicyDesc = fund.FxPolicyDesc ?? string.Empty,
            FactsheetPdfUrl = fund.FactsheetPdfUrl ?? string.Empty,
            AmcFactsheetUrl = fund.AmcFactsheetUrl ?? string.Empty
        };

        // Sample up to ~36 points evenly across history for clean chart rendering
        if (navs.Count > 0)
        {
            const int maxPoints = 36;
            var step = Math.Max(1, navs.Count / maxPoints);
            for (int i = 0; i < navs.Count; i += step)
            {
                resp.SampledNavHistory.Add(new NavPointDto
                {
                    DateIso = navs[i].Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Nav = (double)navs[i].Nav
                });
            }

            var lastIso = navs[^1].Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (resp.SampledNavHistory.Count == 0 || resp.SampledNavHistory[^1].DateIso != lastIso)
            {
                resp.SampledNavHistory.Add(new NavPointDto
                {
                    DateIso = lastIso,
                    Nav = (double)navs[^1].Nav
                });
            }
        }

        return resp;
    }

    public override async Task<FundRankedItemDto> UpdateFundOverrides(
        UpdateFundOverridesRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var fund = await fundMasterRepository.GetByCodeAsync(request.FundCode, ct)
            ?? throw new RpcException(new Status(StatusCode.NotFound, $"ไม่พบกองทุน {request.FundCode}"));

        DateOnly? overrideDate = null;
        if (!string.IsNullOrWhiteSpace(request.LastTaxOrderDateOverrideIso) &&
            DateOnly.TryParseExact(request.LastTaxOrderDateOverrideIso.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            overrideDate = parsed;
        }

        TimeOnly? overrideTime = null;
        if (!string.IsNullOrWhiteSpace(request.CutoffTimeOverrideIso) &&
            TimeOnly.TryParseExact(request.CutoffTimeOverrideIso.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime))
        {
            overrideTime = parsedTime;
        }

        var updated = fund with
        {
            MasterFundTerPct = Math.Clamp(Math.Round((decimal)request.MasterFundTerPct, 4), 0m, 5m),
            LastTaxOrderDateOverride = overrideDate,
            CutoffTimeOverride = overrideTime
        };

        await fundMasterRepository.UpsertAsync(updated, ct);
        var scores = await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);
        var updatedScore = scores.FirstOrDefault(s => s.FundCode.Equals(updated.FundCode, StringComparison.OrdinalIgnoreCase));

        return MapRankedItem(updated, updatedScore);
    }

    public override async Task<FundRankedItemDto> UpsertFund(
        UpsertFundRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var fundCode = request.FundCode?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(fundCode))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "กรุณาระบุชื่อย่อกองทุน (FundCode)"));
        }

        if (!Enum.TryParse<Domain.Enums.FundCategory>(request.Category, ignoreCase: true, out var category))
        {
            category = Domain.Enums.FundCategory.ThaiESG_Equity;
        }

        if (!Enum.TryParse<Domain.Enums.FxPolicyType>(request.FxPolicy, ignoreCase: true, out var fxPolicy))
        {
            fxPolicy = category is Domain.Enums.FundCategory.RMF_US or Domain.Enums.FundCategory.RMF_Global
                ? Domain.Enums.FxPolicyType.Hedged
                : Domain.Enums.FxPolicyType.None;
        }

        var benchmarkSymbol = category switch
        {
            Domain.Enums.FundCategory.ThaiESG_Equity => BenchmarkSymbols.SetEsg,
            Domain.Enums.FundCategory.RMF_US => BenchmarkSymbols.Spx,
            Domain.Enums.FundCategory.RMF_Global => BenchmarkSymbols.MsciWorld,
            _ => BenchmarkSymbols.None
        };

        var existing = await fundMasterRepository.GetByCodeAsync(fundCode, ct);
        var entity = (existing ?? new FundMaster
        {
            FundCode = fundCode,
            CutoffTime = new TimeOnly(15, 30),
            SettlementDays = category is Domain.Enums.FundCategory.RMF_US or Domain.Enums.FundCategory.RMF_Global ? 4 : 2,
            HolidayCountries = category is Domain.Enums.FundCategory.RMF_US ? ["TH", "US"]
                : category is Domain.Enums.FundCategory.RMF_Global ? ["TH", "US", "LU"]
                : ["TH"]
        }) with
        {
            SecProjId = string.IsNullOrWhiteSpace(request.SecProjId) ? existing?.SecProjId : request.SecProjId.Trim(),
            FundNameTh = string.IsNullOrWhiteSpace(request.FundNameTh) ? (existing?.FundNameTh ?? fundCode) : request.FundNameTh.Trim(),
            AmcName = string.IsNullOrWhiteSpace(request.AmcName) ? (existing?.AmcName ?? "ระบุเอง") : request.AmcName.Trim(),
            Category = category,
            BenchmarkSymbol = benchmarkSymbol,
            TerPct = Math.Clamp(Math.Round((decimal)request.TerPct, 4), 0m, 10m),
            MasterFundTerPct = Math.Clamp(Math.Round((decimal)request.MasterFundTerPct, 4), 0m, 5m),
            FxPolicy = fxPolicy,
            RiskLevel = request.RiskLevel is >= 1 and <= 8 ? request.RiskLevel : (category == Domain.Enums.FundCategory.ThaiESG_Bond ? 3 : 6)
        };

        await fundMasterRepository.UpsertAsync(entity, ct);
        var scores = await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);
        var savedScore = scores.FirstOrDefault(s => s.FundCode.Equals(entity.FundCode, StringComparison.OrdinalIgnoreCase));

        return MapRankedItem(entity, savedScore);
    }

    public override async Task<DeleteFundResponse> DeleteFund(
        DeleteFundRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var fundCode = request.FundCode?.Trim();
        if (string.IsNullOrWhiteSpace(fundCode))
        {
            return new DeleteFundResponse { Deleted = false };
        }

        var deleted = await fundMasterRepository.DeleteAsync(fundCode, ct);
        await fundScoreRepository.DeleteByFundCodeAsync(fundCode, ct);
        return new DeleteFundResponse { Deleted = deleted };
    }

    public static FundRankedItemDto MapRankedItem(FundMaster fund, FundScore? score) => new()
    {
        FundCode = fund.FundCode,
        FundNameTh = fund.FundNameTh,
        AmcName = fund.AmcName,
        Category = fund.Category.ToString(),
        IsThaiEsg = fund.IsThaiEsg,
        BenchmarkSymbol = fund.BenchmarkSymbol,
        TerPct = (double)fund.TerPct,
        MasterFundTerPct = (double)fund.MasterFundTerPct,
        TotalFeeDragPct = (double)fund.TotalFeeDragPct,
        FxPolicy = fund.FxPolicy.ToString(),
        RiskLevel = fund.RiskLevel,
        CutoffTimeIso = fund.EffectiveCutoffTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        CutoffTimeOverrideIso = fund.CutoffTimeOverride?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty,
        SettlementDays = fund.SettlementDays,
        LastTaxOrderDateOverrideIso = fund.LastTaxOrderDateOverride?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
        DataDaysCount = score?.DataDaysCount ?? 0,
        IsPartialHistory = score?.IsPartialHistory ?? false,
        HistoryStatusBadge = score?.HistoryStatusBadge ?? "Full History (3Y)",
        HistoryPenaltyMultiplier = (double)(score?.HistoryPenaltyMultiplier ?? 1.00m),
        HasLowLiquidityWarning = score?.HasLowLiquidityWarning ?? false,
        AnnualizedReturn3Y = (double)(score?.AnnualizedReturn3Y ?? 0m),
        Volatility3Y = (double)(score?.Volatility3Y ?? 0m),
        MaxDrawdown3Y = (double)(score?.MaxDrawdown3Y ?? 0m),
        SharpeRatio3Y = (double)(score?.SharpeRatio3Y ?? 0m),
        TaxCushionPct = (double)(score?.TaxCushionPct ?? 0m),
        EffectiveCagr5Y = (double)(score?.EffectiveCagr5Y ?? 0m),
        FeeScore = (double)(score?.FeeScore ?? 0m),
        SafetyOrEfficiencyScore = (double)(score?.SafetyOrEfficiencyScore ?? 0m),
        RiskOrFxBonusScore = (double)(score?.RiskOrFxBonusScore ?? 0m),
        RawScore = (double)(score?.RawScore ?? score?.FinalScore ?? 0m),
        FinalScore = (double)(score?.FinalScore ?? 0m),
        FxRecommendation = score?.FxRecommendation ?? string.Empty,
        RationaleSummary = score?.RationaleSummary ?? string.Empty
    };
}
