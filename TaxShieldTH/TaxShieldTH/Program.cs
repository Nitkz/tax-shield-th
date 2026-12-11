using Microsoft.Extensions.Options;
using MudBlazor.Services;
using TaxShieldTH.Components;
using TaxShieldTH.Data.Configuration;
using TaxShieldTH.Data.DependencyInjection;
using TaxShieldTH.DataCollector.DependencyInjection;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.GrpcServices;
using TaxShieldTH.Services.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

// Core Data (LiteDB), Hybrid Data Collector, Quant Scoring & Execution Tracker
builder.Services.AddTaxShieldData(builder.Configuration);
builder.Services.AddDataCollectorServices(builder.Configuration);
builder.Services.AddTaxShieldScoringServices();
builder.Services.AddTaxShieldExecutionServices();

// gRPC, MudBlazor & Blazor Interactive WebAssembly
builder.Services.AddGrpc();
builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents();

var app = builder.Build();

// Run initial Zero-Key Seed if enabled
var dbOpts = app.Services.GetRequiredService<IOptions<LiteDbOptions>>().Value;
if (dbOpts.SeedOnStartup)
{
    var seeder = app.Services.GetRequiredService<IDatabaseSeeder>();
    await seeder.SeedAsync();

    var rankingOrchestrator = app.Services.GetRequiredService<IFundRankingOrchestrator>();
    await rankingOrchestrator.EvaluateAndSaveAllScoresAsync();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

// Enable gRPC-Web for all mapped gRPC services
app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true });
app.MapGrpcService<SystemStatusGrpcService>();
app.MapGrpcService<SimulatorGrpcService>();
app.MapGrpcService<FundScreenerGrpcService>();
app.MapGrpcService<ExecutionVaultGrpcService>();
app.MapGrpcService<DataSyncGrpcService>();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(TaxShieldTH.Client._Imports).Assembly);

app.Run();
