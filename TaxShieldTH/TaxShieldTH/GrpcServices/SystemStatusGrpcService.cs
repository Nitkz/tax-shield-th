using System.Globalization;
using Grpc.Core;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.GrpcServices;

public sealed class SystemStatusGrpcService(
    ITaxProfileRepository taxProfileRepository,
    IFundMasterRepository fundMasterRepository,
    IDataSyncOrchestrator dataSyncOrchestrator) : SystemStatusGrpc.SystemStatusGrpcBase
{
    public override async Task<GetStatusResponse> GetStatus(GetStatusRequest request, ServerCallContext context)
    {
        var profile = await taxProfileRepository.GetActiveProfileAsync(ct: context.CancellationToken);
        var fundCount = await fundMasterRepository.CountAsync(context.CancellationToken);

        return new GetStatusResponse
        {
            TaxYear = profile.TaxYear,
            DataMode = dataSyncOrchestrator.ActiveDataMode,
            SeededFundCount = fundCount,
            ServerTimeIso = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)
        };
    }
}
