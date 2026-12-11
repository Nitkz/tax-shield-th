using System.Net;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxShieldTH.Contracts.Grpc;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Data.Seeding;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Holidays;
using TaxShieldTH.GrpcServices;
using TaxShieldTH.Services.Execution;
using TaxShieldTH.Services.Scoring;

namespace TaxShieldTH.Tests.Grpc;

public sealed class DashboardGrpcServiceTests
{
    [Fact]
    public async Task FullDashboardWorkflow_Simulator_Screener_Execution_And_Vault_WorksEndToEnd()
    {
        using var stream = new MemoryStream();
        using var ctx = new LiteDbContext(stream);

        var profileRepo = new LiteTaxProfileRepository(ctx);
        var fundRepo = new LiteFundMasterRepository(ctx);
        var navRepo = new LiteNavRecordRepository(ctx);
        var marketRepo = new LiteMarketIndicatorRepository(ctx);
        var scoreRepo = new LiteFundScoreRepository(ctx);
        var lotRepo = new LiteTaxLotRepository(ctx);

        var seeder = new DatabaseSeeder(ctx, profileRepo, fundRepo, navRepo, marketRepo);
        await seeder.SeedAsync();

        var taxCalc = new TaxShieldCalculator();
        var quantCalc = new QuantMetricsCalculator();
        var scoreEngine = new FundScoringEngine();
        var rankingOrchestrator = new FundRankingOrchestrator(
            profileRepo, fundRepo, navRepo, marketRepo, scoreRepo, taxCalc, quantCalc, scoreEngine);
        await rankingOrchestrator.EvaluateAndSaveAllScoresAsync();

        var holidaySvc = new HolidayCalendarService(
            new HttpClient(new OfflineHandler()),
            Options.Create(new DataSourcesOptions()),
            NullLogger<HolidayCalendarService>.Instance);

        var cutoffSvc = new CutoffAndMaturityService(holidaySvc, profileRepo, fundRepo, lotRepo);
        var dipEval = new DipSignalEvaluator();
        var planner = new TranchePlannerService(
            profileRepo, fundRepo, scoreRepo, marketRepo, lotRepo, holidaySvc, cutoffSvc, dipEval);
        var exporter = new ExecutionPlanExporter();

        var callCtx = TestServerCallContext.Create();

        // 1. Simulator gRPC: Load & Update Budget to 180,000 THB (50% ESG / 50% RMF)
        var simGrpc = new SimulatorGrpcService(profileRepo, taxCalc, rankingOrchestrator);
        var initialSim = await simGrpc.GetProfileAndSimulate(new GetProfileRequest { TaxYear = 2569 }, callCtx);
        Assert.Equal(167_098, initialSim.Profile.TargetBudget);

        initialSim.Profile.TargetBudget = 180_000;
        initialSim.Profile.EsgSharePct = 50;
        var savedSim = await simGrpc.SaveProfile(new SaveProfileRequest { Profile = initialSim.Profile }, callCtx);
        Assert.Equal(180_000, savedSim.Simulation.Budget);
        Assert.Equal(90_000, savedSim.Simulation.EsgAllocated);
        Assert.Equal(90_000, savedSim.Simulation.RmfAllocated);

        // 2. Screener gRPC: Snapshot & Override MasterFundTerPct
        var screenerGrpc = new FundScreenerGrpcService(
            fundRepo, scoreRepo, navRepo, marketRepo, scoreEngine, rankingOrchestrator);
        var snapshot = await screenerGrpc.GetScreenerSnapshot(new GetScreenerRequest(), callCtx);
        Assert.Equal(8, snapshot.Funds.Count);

        var detail = await screenerGrpc.GetFundDetail(new GetFundDetailRequest { FundCode = "SCBRMS&P500" }, callCtx);
        Assert.NotEmpty(detail.SampledNavHistory);

        var overridden = await screenerGrpc.UpdateFundOverrides(new UpdateFundOverridesRequest
        {
            FundCode = "SCBRMS&P500",
            MasterFundTerPct = 0.05,
            LastTaxOrderDateOverrideIso = "2026-12-28"
        }, callCtx);
        Assert.Equal(0.05, overridden.MasterFundTerPct, precision: 4);
        Assert.Equal("2026-12-28", overridden.LastTaxOrderDateOverrideIso);

        // 3. Execution & Vault gRPC: Get Plan -> Record Purchase -> Update NAV -> Verify Vault
        var execVaultGrpc = new ExecutionVaultGrpcService(
            planner, cutoffSvc, exporter, marketRepo, lotRepo, profileRepo, fundRepo, taxCalc);

        var planBefore = await execVaultGrpc.GetDecemberPlan(new GetDecemberPlanRequest { TrancheCount = 4 }, callCtx);
        Assert.Equal(180_000, planBefore.TotalTargetBudgetThb);
        Assert.Equal(4, planBefore.MarketRadar.Count);
        Assert.NotEmpty(planBefore.PlanMarkdown);

        var createdLot = await execVaultGrpc.RecordPurchase(new RecordPurchaseGrpcRequest
        {
            TaxYear = 2569,
            FundCode = "KKP GB THAIESG",
            PurchaseDateIso = "2026-12-15",
            AmountThb = 30_000,
            HasNavAtPurchase = false,
            TrancheNo = 1
        }, callCtx);

        Assert.Equal("2031-12-15", createdLot.EligibleSellDateIso);
        Assert.False(createdLot.HasNav);

        // Later T+2 NAV arrives -> update NAV to 10.5000
        var updatedLot = await execVaultGrpc.UpdateTaxLotNav(new UpdateTaxLotNavRequest
        {
            LotId = createdLot.Id,
            NavAtPurchase = 10.5000
        }, callCtx);

        Assert.True(updatedLot.HasNav);
        Assert.Equal(2857.1429, updatedLot.Units, precision: 4);

        // Verify remaining plan budget automatically decreased to 150,000 THB
        var planAfter = await execVaultGrpc.GetDecemberPlan(new GetDecemberPlanRequest { TrancheCount = 4 }, callCtx);
        Assert.Equal(30_000, planAfter.TotalExecutedAmountThb);
        Assert.Equal(150_000, planAfter.TotalRemainingBudgetThb);

        // Verify Vault summary
        var vault = await execVaultGrpc.GetTaxVault(new GetTaxVaultRequest { TaxYear = 2569 }, callCtx);
        Assert.Equal(1, vault.ExecutedLotCount);
        Assert.Equal(30_000, vault.TotalInvestedThb);
        Assert.Equal(7_500, vault.EstimatedTaxSavedLockedThb); // 25% of 30,000
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private sealed class TestServerCallContext : ServerCallContext
    {
        public static ServerCallContext Create() => new TestServerCallContext();
        protected override string MethodCore => "TestMethod";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "ipv4:127.0.0.1:5000";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(5);
        protected override Metadata RequestHeadersCore { get; } = [];
        protected override CancellationToken CancellationTokenCore => CancellationToken.None;
        protected override Metadata ResponseTrailersCore { get; } = [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore { get; } = new("anonymous", []);
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
