using Grpc.Net.Client;
using Grpc.Net.Client.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;
using TaxShieldTH.Contracts.Grpc;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddMudServices();

builder.Services.AddSingleton(sp =>
{
    var httpHandler = new GrpcWebHandler(GrpcWebMode.GrpcWeb, new HttpClientHandler());
    return GrpcChannel.ForAddress(builder.HostEnvironment.BaseAddress, new GrpcChannelOptions
    {
        HttpHandler = httpHandler
    });
});

builder.Services.AddScoped(sp => new SystemStatusGrpc.SystemStatusGrpcClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddScoped(sp => new SimulatorGrpc.SimulatorGrpcClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddScoped(sp => new FundScreenerGrpc.FundScreenerGrpcClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddScoped(sp => new ExecutionVaultGrpc.ExecutionVaultGrpcClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddScoped(sp => new DataSyncGrpc.DataSyncGrpcClient(sp.GetRequiredService<GrpcChannel>()));

await builder.Build().RunAsync();
