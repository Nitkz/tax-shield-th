using System.Globalization;
using Grpc.Core;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.GrpcServices;

public sealed class DataSyncGrpcService(
    IDataSyncOrchestrator dataSyncOrchestrator,
    ICsvNavImportService csvNavImportService,
    IFundRankingOrchestrator fundRankingOrchestrator) : DataSyncGrpc.DataSyncGrpcBase
{
    public override async Task<SyncAllDataResponse> SyncAllData(
        SyncAllDataRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var report = await dataSyncOrchestrator.SyncAllAsync(request.ForceRefresh, ct: ct);
        await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);

        var resp = new SyncAllDataResponse
        {
            SyncedAtIso = report.SyncedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ActiveMode = report.ActiveMode,
            TotalRecordsUpserted = report.TotalRecordsUpserted
        };

        resp.Items.AddRange(report.Items.Select(i => new SyncItemDto
        {
            SourceName = i.SourceName,
            Succeeded = i.Succeeded,
            UsedCache = i.UsedCache,
            RecordsUpserted = i.RecordsUpserted,
            Message = i.Message
        }));

        resp.Warnings.AddRange(report.Warnings);
        return resp;
    }

    public override async Task<ImportNavCsvResponse> ImportNavCsv(
        ImportNavCsvRequest request,
        ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var defaultFund = string.IsNullOrWhiteSpace(request.DefaultFundCode) ? null : request.DefaultFundCode.Trim();
        var result = await csvNavImportService.ImportCsvAsync(request.CsvContent, defaultFund, ct);

        if (result.RecordsUpserted > 0)
        {
            await fundRankingOrchestrator.EvaluateAndSaveAllScoresAsync(ct: ct);
        }

        var resp = new ImportNavCsvResponse
        {
            RowsRead = result.RowsRead,
            RecordsUpserted = result.RecordsUpserted,
            RowsSkipped = result.RowsSkipped
        };

        resp.Warnings.AddRange(result.Warnings);
        return resp;
    }
}
