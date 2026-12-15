using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxShieldTH.DataCollector.Configuration;
using TaxShieldTH.DataCollector.Holidays;
using TaxShieldTH.DataCollector.Import;
using TaxShieldTH.DataCollector.Market;
using TaxShieldTH.DataCollector.Orchestration;
using TaxShieldTH.DataCollector.Sec;
using TaxShieldTH.DataCollector.Validation;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.DataCollector.DependencyInjection;

public static class DataCollectorServiceCollectionExtensions
{
    public const string ResilientHttpClientName = "TaxShieldDataCollector";

    public static IServiceCollection AddDataCollectorServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<DataSourcesOptions>(configuration.GetSection(DataSourcesOptions.SectionName));

        services.AddHttpClient(ResilientHttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(25);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) TaxShieldTH/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json,text/csv,*/*");
        })
        .AddStandardResilienceHandler();

        services.AddSingleton<IMarketDataCollector>(sp =>
            new MarketDataCollector(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(ResilientHttpClientName),
                sp.GetRequiredService<IMarketIndicatorRepository>(),
                sp.GetRequiredService<IOptions<DataSourcesOptions>>(),
                sp.GetRequiredService<ILogger<MarketDataCollector>>()));

        services.AddSingleton<ISecFundApiClient>(sp =>
            new SecFundApiClient(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(ResilientHttpClientName),
                sp.GetRequiredService<IFundMasterRepository>(),
                sp.GetRequiredService<INavRecordRepository>(),
                sp.GetRequiredService<IOptions<DataSourcesOptions>>(),
                sp.GetRequiredService<ILogger<SecFundApiClient>>(),
                sp.GetRequiredService<DataValidationService>(),
                sp.GetRequiredService<ITaxFundCatalogRepository>()));

        services.AddSingleton<IHolidayCalendarService>(sp =>
            new HolidayCalendarService(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(ResilientHttpClientName),
                sp.GetRequiredService<IOptions<DataSourcesOptions>>(),
                sp.GetRequiredService<ILogger<HolidayCalendarService>>()));

        services.AddSingleton<DataValidationService>();
        services.AddSingleton<ICsvNavImportService, CsvNavImportService>();
        services.AddSingleton<IDataSyncOrchestrator, DataSyncOrchestrator>();

        return services;
    }
}
