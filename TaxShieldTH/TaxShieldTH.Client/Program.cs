using Grpc.Net.Client;
using Grpc.Net.Client.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using MudBlazor.Services;
using TaxShieldTH.Client.Services;
using TaxShieldTH.Contracts.Grpc;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddMudServices();

builder.Services.AddSingleton(sp =>
{
    var httpHandler = new GrpcWebHandler(GrpcWebMode.GrpcWeb, new BrowserStreamingHandler(new HttpClientHandler()));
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
builder.Services.AddScoped(sp => new TaxFundAnalyzerGrpc.TaxFundAnalyzerGrpcClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddScoped<CompareSelectionState>();

await builder.Build().RunAsync();

internal sealed class BrowserStreamingHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.SetBrowserResponseStreamingEnabled(true);
        return base.SendAsync(request, cancellationToken);
    }
}
