using System.Threading.Channels;
using Grpc.Core;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Domain.Enums;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Domain.Models;

namespace TaxShieldTH.GrpcServices;

public sealed class TaxFundAnalyzerGrpcService(
    ITaxFundCatalogRepository catalogRepository,
    IFundMasterRepository fundMasterRepository,
    ISecFundApiClient secFundApiClient,
    IFundRankingOrchestrator rankingOrchestrator,
    ITaxFundComparisonService comparisonService,
    TaxShieldTH.Services.CatalogSyncCoordinator catalogSyncCoordinator,
    TaxShieldTH.Services.CompareCoordinator compareCoordinator) : TaxFundAnalyzerGrpc.TaxFundAnalyzerGrpcBase
{
    public override async Task<TaxCatalogStatusResponse> GetTaxCatalogStatus(
        GetTaxCatalogStatusRequest request,
        ServerCallContext context)
    {
        var all = await catalogRepository.GetAllAsync(context.CancellationToken);
        var amcs = await catalogRepository.GetAmcsAsync(context.CancellationToken);

        var resp = new TaxCatalogStatusResponse
        {
            TotalFunds = all.Count,
            ThaiEsgCount = all.Count(x => x.TaxType == TaxFundType.ThaiESG),
            RmfCount = all.Count(x => x.TaxType == TaxFundType.RMF),
            HasSecFactsheetKey = secFundApiClient.IsFactsheetConfigured,
            HasSecDailyInfoKey = secFundApiClient.IsDailyInfoConfigured
        };

        resp.Amcs.AddRange(amcs.Select(a => new AmcOptionDto
        {
            AmcUniqueId = a.AmcUniqueId,
            AmcNameTh = a.AmcNameTh
        }));

        return resp;
    }

    public override async Task<SyncAllThaiTaxFundsResponse> SyncAllThaiTaxFunds(
        SyncAllThaiTaxFundsRequest request,
        ServerCallContext context)
    {
        var result = await secFundApiClient.SyncAllThaiTaxFundsCatalogAsync(context.CancellationToken);
        return new SyncAllThaiTaxFundsResponse
        {
            Succeeded = result.Succeeded,
            RecordsUpserted = result.RecordsUpserted,
            Message = result.Message
        };
    }

    public override async Task SyncAllThaiTaxFundsStream(
        SyncAllThaiTaxFundsRequest request,
        IServerStreamWriter<CatalogSyncProgressDto> responseStream,
        ServerCallContext context)
    {
        var channel = Channel.CreateUnbounded<CatalogSyncProgress>();
        var progress = new Progress<CatalogSyncProgress>(p => channel.Writer.TryWrite(p));

        var syncTask = Task.Run(async () =>
        {
            try
            {
                var res = await secFundApiClient.SyncAllThaiTaxFundsCatalogAsync(progress, context.CancellationToken);
                if (!res.Succeeded)
                {
                    channel.Writer.TryWrite(new CatalogSyncProgress(0, 0, 0, 0, true, false, res.Message));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                channel.Writer.TryWrite(new CatalogSyncProgress(0, 0, 0, 0, true, false, ex.Message));
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }, context.CancellationToken);

        await foreach (var item in channel.Reader.ReadAllAsync(context.CancellationToken))
        {
            await responseStream.WriteAsync(new CatalogSyncProgressDto
            {
                PageNumber = item.PageNumber,
                TotalProfilesScanned = item.TotalProfilesScanned,
                TaxFundsMatched = item.TaxFundsMatched,
                AmcsDiscovered = item.AmcsDiscovered,
                IsCompleted = item.IsCompleted,
                Succeeded = item.Succeeded,
                Message = item.Message
            }, context.CancellationToken);
        }

        await syncTask;
    }

    public override Task<CatalogSyncProgressDto> StartCatalogSync(
        SyncAllThaiTaxFundsRequest request,
        ServerCallContext context)
    {
        var p = catalogSyncCoordinator.StartIfNotRunning();
        return Task.FromResult(ToProgressDto(p));
    }

    public override Task<CatalogSyncProgressDto> GetCatalogSyncProgress(
        GetTaxCatalogStatusRequest request,
        ServerCallContext context)
    {
        var p = catalogSyncCoordinator.GetSnapshot();
        return Task.FromResult(ToProgressDto(p));
    }

    private static CatalogSyncProgressDto ToProgressDto(CatalogSyncProgress item) => new()
    {
        PageNumber = item.PageNumber,
        TotalProfilesScanned = item.TotalProfilesScanned,
        TaxFundsMatched = item.TaxFundsMatched,
        AmcsDiscovered = item.AmcsDiscovered,
        IsCompleted = item.IsCompleted,
        Succeeded = item.Succeeded,
        Message = item.Message
    };

    public override async Task<SearchTaxFundCatalogResponse> SearchTaxFundCatalog(
        SearchTaxFundCatalogRequest request,
        ServerCallContext context)
    {
        TaxFundType? taxType = Enum.TryParse<TaxFundType>(request.TaxType, ignoreCase: true, out var parsedType)
            ? parsedType
            : null;
        TaxFundAssetPolicy? assetPolicy = Enum.TryParse<TaxFundAssetPolicy>(request.AssetPolicy, ignoreCase: true, out var parsedPolicy)
            ? parsedPolicy
            : null;

        var (items, totalCount) = await catalogRepository.SearchAsync(
            keyword: request.Keyword,
            taxType: taxType,
            assetPolicy: assetPolicy,
            amcUniqueId: string.IsNullOrWhiteSpace(request.AmcUniqueId) ? null : request.AmcUniqueId,
            skip: request.Skip,
            take: request.Take <= 0 ? 50 : request.Take,
            ct: context.CancellationToken);

        var activeFundCodes = (await fundMasterRepository.GetAllAsync(context.CancellationToken))
            .Select(f => f.FundCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var resp = new SearchTaxFundCatalogResponse { TotalCount = totalCount };
        resp.Items.AddRange(items.Select(x => new TaxFundCatalogItemDto
        {
            ProjId = x.ProjId,
            FundCode = x.FundCode,
            FundNameTh = x.FundNameTh,
            FundNameEn = x.FundNameEn,
            AmcUniqueId = x.AmcUniqueId,
            AmcNameTh = x.AmcNameTh,
            TaxType = x.TaxType.ToString(),
            AssetPolicy = x.AssetPolicy.ToString(),
            RegisDateIso = x.RegisDate?.ToString("yyyy-MM-dd") ?? string.Empty,
            IsInActiveScreener = activeFundCodes.Contains(x.FundCode),
            IsDeepSynced = x.IsDeepSynced
        }));

        return resp;
    }

    public override async Task<AddFundToActiveScreenerResponse> AddFundToActiveScreener(
        AddFundToActiveScreenerRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.ProjIdOrCode))
        {
            return new AddFundToActiveScreenerResponse
            {
                Succeeded = false,
                Message = "กรุณาระบุรหัสกองทุน"
            };
        }

        var synced = await secFundApiClient.DeepSyncTaxFundAsync(request.ProjIdOrCode, ct: context.CancellationToken);
        if (synced is null)
        {
            return new AddFundToActiveScreenerResponse
            {
                Succeeded = false,
                Message = $"ไม่พบข้อมูลกองทุน {request.ProjIdOrCode} ในทะเบียน"
            };
        }

        await rankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: context.CancellationToken);

        return new AddFundToActiveScreenerResponse
        {
            Succeeded = true,
            FundCode = synced.FundCode,
            Message = $"เพิ่ม {synced.FundCode} เข้าตาราง Fund Screener และซิงก์ข้อมูลล่าสุดแล้ว"
        };
    }

    public override async Task<CompareTaxFundsResponse> CompareTaxFunds(
        CompareTaxFundsRequest request,
        ServerCallContext context)
    {
        if (request.FundCodesOrProjIds.Count < 2)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "ต้องเลือกกองทุนอย่างน้อย 2 กองทุนเพื่อเปรียบเทียบ"));
        }

        var resolvedCodes = new List<string>();
        foreach (var idOrCode in request.FundCodesOrProjIds.Take(4))
        {
            var catalogItem = await catalogRepository.GetByProjIdAsync(idOrCode, context.CancellationToken)
                ?? await catalogRepository.GetByFundCodeAsync(idOrCode, context.CancellationToken);

            if (catalogItem is not null && !catalogItem.IsDeepSynced)
            {
                var synced = await secFundApiClient.DeepSyncTaxFundAsync(catalogItem.ProjId, ct: context.CancellationToken);
                if (synced is not null)
                {
                    resolvedCodes.Add(synced.FundCode);
                    continue;
                }
            }

            resolvedCodes.Add(catalogItem?.FundCode ?? idOrCode.Trim().ToUpperInvariant());
        }

        var timeframe = Enum.TryParse<ComparisonTimeframe>(request.Timeframe, ignoreCase: true, out var tf)
            ? tf
            : ComparisonTimeframe.Y1;

        var result = await comparisonService.CompareAsync(resolvedCodes, timeframe, ct: context.CancellationToken);
        return MapComparisonResult(result);
    }

    public override Task<CompareSyncProgressDto> StartCompareTaxFunds(
        CompareTaxFundsRequest request,
        ServerCallContext context)
    {
        if (request.FundCodesOrProjIds.Count < 2)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "ต้องเลือกกองทุนอย่างน้อย 2 กองทุนเพื่อเปรียบเทียบ"));
        }

        var timeframe = Enum.TryParse<ComparisonTimeframe>(request.Timeframe, ignoreCase: true, out var tf)
            ? tf
            : ComparisonTimeframe.Y1;

        var progress = compareCoordinator.StartCompare(request.FundCodesOrProjIds, timeframe);
        return Task.FromResult(MapCompareProgress(progress));
    }

    public override Task<CompareSyncProgressDto> GetCompareTaxFundsProgress(
        GetCompareProgressRequest request,
        ServerCallContext context)
    {
        var progress = compareCoordinator.GetProgress(request.JobId);
        if (progress is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "ไม่พบงานเปรียบเทียบที่ระบุ"));
        }

        return Task.FromResult(MapCompareProgress(progress));
    }

    private static CompareSyncProgressDto MapCompareProgress(CompareSyncProgress progress)
    {
        var dto = new CompareSyncProgressDto
        {
            JobId = progress.JobId,
            CurrentStep = progress.CurrentStep,
            TotalSteps = progress.TotalSteps,
            CurrentFundCode = progress.CurrentFundCode,
            IsCompleted = progress.IsCompleted,
            Succeeded = progress.Succeeded,
            Message = progress.Message
        };

        if (progress.Result is not null)
        {
            dto.Result = MapComparisonResult(progress.Result);
        }

        return dto;
    }

    private static CompareTaxFundsResponse MapComparisonResult(TaxFundComparisonResult result)
    {

        var resp = new CompareTaxFundsResponse
        {
            Timeframe = result.Timeframe.ToString(),
            CommonStartDateIso = result.CommonStartDate.ToString("yyyy-MM-dd"),
            CommonEndDateIso = result.CommonEndDate.ToString("yyyy-MM-dd"),
            TaxBreakEvenFloorIndex = (double)result.TaxBreakEvenFloorIndex
        };

        foreach (var series in result.NormalizedSeries)
        {
            var dto = new NormalizedFundSeriesDto { FundCode = series.FundCode };
            dto.Points.AddRange(series.Points.Select(p => new NormalizedNavPointDto
            {
                DateIso = p.Date.ToString("yyyy-MM-dd"),
                NormalizedIndex = (double)p.NormalizedIndex
            }));
            resp.NormalizedSeries.Add(dto);
        }

        foreach (var row in result.FundRows)
        {
            resp.FundRows.Add(new TaxFundComparisonRowDto
            {
                FundCode = row.FundCode,
                FundNameTh = row.FundNameTh,
                AmcName = row.AmcName,
                TaxType = row.TaxType.ToString(),
                AssetPolicy = row.AssetPolicy.ToString(),
                FxPolicy = row.FxPolicy.ToString(),
                RiskLevel = row.RiskLevel,
                TaxCushionPct = (double)row.TaxCushionPct,
                ProjectedUnlockDateIso = row.ProjectedUnlockDate.ToString("yyyy-MM-dd"),
                LockupYears = (double)row.LockupYears,
                TaxQuotaNoteTh = row.TaxQuotaNoteTh,
                Return3MPct = (double)row.Return3MPct,
                Return6MPct = (double)row.Return6MPct,
                Return1YPct = (double)row.Return1YPct,
                AnnualizedReturn3YPct = (double)row.AnnualizedReturn3YPct,
                TaxAdjustedEffectiveCagr5YPct = (double)row.TaxAdjustedEffectiveCagr5YPct,
                FinalScore = (double)row.FinalScore,
                HistoryPenaltyLabel = row.HistoryPenaltyLabel,
                MaxDrawdownPct = (double)row.MaxDrawdownPct,
                TaxCushionSafetyMarginPct = (double)row.TaxCushionSafetyMarginPct,
                MaxRecoveryDays = row.MaxRecoveryDays,
                AnnualizedVolatilityPct = (double)row.AnnualizedVolatilityPct,
                SharpeRatio = (double)row.SharpeRatio,
                SortinoRatio = (double)row.SortinoRatio,
                CalmarRatio = (double)row.CalmarRatio,
                FrontEndFeePct = (double)row.FrontEndFeePct,
                AnnualTotalTerPct = (double)row.AnnualTotalTerPct,
                SwitchingOutFeePct = (double)row.SwitchingOutFeePct,
                FiveYearTotalFeeDragThb = (double)row.FiveYearTotalFeeDragThb,
                FiveYearTotalFeeDragPct = (double)row.FiveYearTotalFeeDragPct
            });
        }

        foreach (var kv in result.WinnerByMetric)
        {
            resp.WinnerByMetric[kv.Key] = kv.Value;
        }

        resp.Correlations.AddRange(result.Correlations.Select(c => new PairwiseCorrelationEntryDto
        {
            FundCodeA = c.FundCodeA,
            FundCodeB = c.FundCodeB,
            Correlation = (double)c.Correlation
        }));

        resp.Warnings.AddRange(result.Warnings);
        return resp;
    }
}
