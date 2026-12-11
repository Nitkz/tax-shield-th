using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaxShieldTH.Data.Configuration;
using TaxShieldTH.Data.Context;
using TaxShieldTH.Data.Repositories;
using TaxShieldTH.Data.Seeding;
using TaxShieldTH.Domain.Interfaces;

namespace TaxShieldTH.Data.DependencyInjection;

public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddTaxShieldData(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.Configure<LiteDbOptions>(configuration.GetSection(LiteDbOptions.SectionName));

        services.AddSingleton<LiteDbContext>();
        services.AddSingleton<ITaxProfileRepository, LiteTaxProfileRepository>();
        services.AddSingleton<IFundMasterRepository, LiteFundMasterRepository>();
        services.AddSingleton<INavRecordRepository, LiteNavRecordRepository>();
        services.AddSingleton<IMarketIndicatorRepository, LiteMarketIndicatorRepository>();
        services.AddSingleton<IFundScoreRepository, LiteFundScoreRepository>();
        services.AddSingleton<ITaxLotRepository, LiteTaxLotRepository>();
        services.AddSingleton<IDatabaseSeeder, DatabaseSeeder>();

        return services;
    }
}
