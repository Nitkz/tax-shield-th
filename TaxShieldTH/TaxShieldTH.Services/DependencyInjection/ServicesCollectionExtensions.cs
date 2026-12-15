using Microsoft.Extensions.DependencyInjection;
using TaxShieldTH.Domain.Interfaces;
using TaxShieldTH.Services.Comparison;
using TaxShieldTH.Services.Execution;
using TaxShieldTH.Services.Scoring;

namespace TaxShieldTH.Services.DependencyInjection;

public static class ServicesCollectionExtensions
{
    public static IServiceCollection AddTaxShieldScoringServices(this IServiceCollection services)
    {
        services.AddSingleton<ITaxShieldCalculator, TaxShieldCalculator>();
        services.AddSingleton<IQuantMetricsCalculator, QuantMetricsCalculator>();
        services.AddSingleton<IFundScoringEngine, FundScoringEngine>();
        services.AddSingleton<IFundRankingOrchestrator, FundRankingOrchestrator>();
        services.AddSingleton<ITaxFundComparisonService, TaxFundComparisonService>();

        return services;
    }

    public static IServiceCollection AddTaxShieldExecutionServices(this IServiceCollection services)
    {
        services.AddSingleton<ICutoffAndMaturityService, CutoffAndMaturityService>();
        services.AddSingleton<IDipSignalEvaluator, DipSignalEvaluator>();
        services.AddSingleton<ITranchePlannerService, TranchePlannerService>();
        services.AddSingleton<IExecutionPlanExporter, ExecutionPlanExporter>();

        return services;
    }
}
