using MudBlazor.Services;
using TaxShieldTH.Components;
using TaxShieldTH.Data.DependencyInjection;
using TaxShieldTH.DataCollector.DependencyInjection;
using TaxShieldTH.GrpcServices;
using TaxShieldTH.Services.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// Core Data (LiteDB), Hybrid Data Collector, Quant Scoring & Execution Tracker
builder.Services.AddTaxShieldData(builder.Configuration);
builder.Services.AddDataCollectorServices(builder.Configuration);
builder.Services.AddTaxShieldScoringServices();
builder.Services.AddTaxShieldExecutionServices();
builder.Services.AddSingleton<TaxShieldTH.Services.CatalogSyncCoordinator>();
builder.Services.AddSingleton<TaxShieldTH.Services.CompareCoordinator>();
builder.Services.AddSingleton<TaxShieldTH.Services.MarketSyncCoordinator>();

// gRPC, MudBlazor & Blazor Interactive WebAssembly
builder.Services.AddGrpc();
builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents();

var app = builder.Build();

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
app.MapGrpcService<TaxFundAnalyzerGrpcService>();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(TaxShieldTH.Client._Imports).Assembly);

app.Run();
