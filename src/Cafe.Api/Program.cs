using Microsoft.AspNetCore.RateLimiting;
using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
var builder = WebApplication.CreateBuilder(args.Where(a => a != "--migrate" && a != "--bootstrap-owner").ToArray());
var connection = builder.Configuration.GetConnectionString("Cafe") ?? throw new InvalidOperationException("ConnectionStrings:Cafe required");
QualificationHost.Configure(builder,connection);
OperationalStage.Configure(builder,connection,args);
ProductionHost.Configure(builder);
OperationalHost.Configure(builder,args);
builder.Services.AddDbContext<CafeDbContext>(o => o.UseNpgsql(connection));
builder.Services.AddScoped<IBranchAccess,BranchAccess>();
builder.Services.AddScoped<IPlatformTransactions,PlatformTransactions>();
builder.Services.AddScoped<ApprovalContext>();
builder.Services.AddScoped<DeviceFence>();
builder.Services.AddScoped<DeliveryEligibility>();
builder.Services.AddAuthentication("Session").AddScheme<AuthenticationSchemeOptions,SessionAuthentication>("Session",_=>{});
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();
builder.Services.AddAntiforgery(o=>{o.HeaderName="X-CSRF-TOKEN";o.Cookie.Name="__Host-cafe-csrf";o.Cookie.Path="/";o.Cookie.HttpOnly=true;o.Cookie.SecurePolicy=CookieSecurePolicy.Always;o.Cookie.SameSite=SameSiteMode.Strict;});
builder.Services.AddRateLimiter(o=>{o.RejectionStatusCode=429;o.AddPolicy("login",c=>System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString()??"unknown",_=>new(){PermitLimit=10,Window=TimeSpan.FromMinutes(1),QueueLimit=0}));});
builder.Services.AddSignalR();

List<ICafeModule> modules = [];
#if CAFE_ERP_MODULE
modules.Add(new Cafe.Api.Modules.Erp.ErpModule());
#endif
#if CAFE_SALES_MODULE
modules.Add(new Cafe.Api.Modules.Sales.SalesModule());
#endif
// Only internal service registration. Business routes remain disabled until explicit qualification.
foreach(var module in modules) module.Register(builder.Services);
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS) && CAFE_ERP_MODULE
builder.Services.AddScoped<Cafe.Api.Modules.Erp.IErpProcurement,Cafe.Api.Modules.Erp.PostgresErpTransactions>();
#endif
var app = builder.Build();
app.UseExceptionHandler();
ProductionHost.Use(app);
OperationalHost.Use(app,args);
OperationalStage.Use(app);
QualificationHost.StaticWeb(app);
app.UseRouting();
app.UseAuthentication();
OperationalRoutes.Use(app);
app.UseAuthorization();
app.UseRateLimiter();
app.Use(async (context,next)=>{
 if(context.Request.Path.StartsWithSegments("/hubs/platform") && context.Request.Headers.TryGetValue("Origin",out var origin) && origin.ToString() != $"{context.Request.Scheme}://{context.Request.Host}")
 {context.Response.StatusCode=403;return;}
 if((context.Request.Path.StartsWithSegments("/api/v1") || context.Request.Path.StartsWithSegments("/hubs/platform")) && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method))
 {
  try {await context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().ValidateRequestAsync(context);}
  catch(Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException){context.Response.StatusCode=400;await context.Response.WriteAsJsonAsync(new{code="csrf_invalid"});return;}
 }
 if(context.Request.Path.StartsWithSegments("/api/v1"))context.Response.Headers.CacheControl="no-store";
 await next();
});
if (args.Contains("--bootstrap-owner"))
{
 await using var scope = app.Services.CreateAsyncScope();
 await IamEndpoints.BootstrapAsync(scope.ServiceProvider.GetRequiredService<CafeDbContext>(),builder.Configuration,default);
 return;
}
if (args.Contains("--migrate"))
{
 await using var scope = app.Services.CreateAsyncScope();
 var db = scope.ServiceProvider.GetRequiredService<CafeDbContext>();
 await db.Database.MigrateAsync();
 return;
}
#if CAFE_OPERATIONAL_BUSINESS
if (args.Contains("--verify-operational-db"))
{
 await using var scope=app.Services.CreateAsyncScope();
 await OperationalDatabase.VerifyAsync(scope.ServiceProvider.GetRequiredService<CafeDbContext>(),app.Configuration,default);
 return;
}
#endif
#if !CAFE_QUALIFICATION_HOST
if(builder.Configuration["CAFE_HOST_MODE"]=="production")
{
 await using var scope=app.Services.CreateAsyncScope();
 await ProductionDatabase.VerifyAsync(scope.ServiceProvider.GetRequiredService<CafeDbContext>(),app.Configuration,default);
}
#endif
#if CAFE_OPERATIONAL_BUSINESS
if(!args.Contains("--inspect-contract"))
{
 await using var scope=app.Services.CreateAsyncScope();
 await OperationalDatabase.VerifyAsync(scope.ServiceProvider.GetRequiredService<CafeDbContext>(),app.Configuration,default);
}
#endif
app.MapGet("/health/live",()=>Results.Ok(new {status="live"}));
app.MapGet("/health/ready",async (CafeDbContext db,CancellationToken ct)=> await SchemaReadiness.IsReadyAsync(db,ct) ? Results.Ok(new {status="ready"}) : Results.StatusCode(503));

var api = app.MapGroup("/api/v1").RequireAuthorization();
IamEndpoints.Map(app,api);
DeviceCustody.Map(api);
#if !CAFE_OPERATIONAL_STAGING
app.MapHub<PlatformHub>("/hubs/platform").RequireAuthorization();
api.MapGet("/platform/access/{branchId:guid}/{feature}/{action}",async (Guid branchId,string feature,string action,HttpContext context,IBranchAccess access,CancellationToken ct) =>
{
 if (!Guid.TryParse(context.User.FindFirst("session_id")?.Value,out var session)) return Results.Unauthorized();
 return await access.RequireAsync(session,branchId,feature,action,ct) is null ? Results.Forbid() : Results.Ok();
});
api.MapGet("/platform/outbox/{branchId:guid}",async (Guid branchId,long after,HttpContext context,IBranchAccess access,CafeDbContext db,CancellationToken ct) =>
{
 if(after<0) return Results.BadRequest();
 if (!Guid.TryParse(context.User.FindFirst("session_id")?.Value,out var session)) return Results.Unauthorized();
 if(await access.RequireAsync(session,branchId,"platform","outbox.read",ct) is null) return Results.Forbid();
 var watermark=await db.Outbox.Where(e=>e.BranchId==branchId).MaxAsync(e=>(long?)e.Sequence,ct)??0;
 if(after>watermark)return Results.Conflict(new{code="cursor_ahead"});
 var page=await db.Outbox.AsNoTracking().Where(e=>e.BranchId==branchId && e.Sequence>after && e.Sequence<=watermark).OrderBy(e=>e.Sequence).Take(100).ToListAsync(ct);
 if(page.Where((e,i)=>e.Sequence!=after+1+i).Any() || (page.Count==0 && after<watermark)) return Results.Conflict(new {code="cursor_gap"});
 return Results.Ok(new {events=page,next=page.Count==0?after:page[^1].Sequence});
});
#endif
#if CAFE_OPERATIONAL_STAGING
await OperationalStage.VerifyAsync(app);
OperationalStage.Map(api);
OperationalStage.VerifyRoutes(app);
#endif
// Ordinary binary has no operational endpoints, even when modules are present.
#if CAFE_QUALIFICATION_BUSINESS
QualificationRoutes.Map(api);
#endif
#if CAFE_OPERATIONAL_BUSINESS
QualificationRoutes.MapBusiness(api.MapGroup("/business/branches/{branchId:guid}").RequireAuthorization());
OperationalRoutes.Verify(app);
if (args.Contains("--inspect-contract"))
{
 var routes = ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources
  .SelectMany(source => source.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
  .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? [])
   .Select(method => new { method, path = endpoint.RoutePattern.RawText }));
 Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(routes.OrderBy(route => route.path).ThenBy(route => route.method)));
 return;
}
#endif
// Do not call module.Map until each authorized route and feature has passed integrated qualification.
app.Run();
public partial class Program { }
