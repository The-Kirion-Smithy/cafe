using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

// Registration and activation are W04-owned. No public routes in this checkpoint.
public sealed class SalesModule : ICafeModule
{
    public void Register(IServiceCollection services)=>services.AddScoped<SalesTransactions>();
    public void Map(RouteGroupBuilder routes) { }
}
