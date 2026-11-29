using Cafe.Api.Platform;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cafe.Api.Modules.Erp;

// W04 owns explicit registration; no public ERP route until authorization,
// source approval, real migration and full integrated acceptance are qualified.
public sealed class ErpModule : ICafeModule
{
    public void Register(IServiceCollection services)
    {
        services.AddScoped<PostgresErpTransactions>();
        services.AddScoped<IErpTransactions>(sp=>sp.GetRequiredService<PostgresErpTransactions>());
        services.AddScoped<IErpFinance>(sp=>sp.GetRequiredService<PostgresErpTransactions>());
    }
    public void Map(RouteGroupBuilder routes) { }
}
