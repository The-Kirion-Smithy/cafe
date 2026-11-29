using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Cafe") ?? throw new InvalidOperationException("ConnectionStrings:Cafe required");
builder.Services.AddDbContext<CafeDbContext>(o => o.UseNpgsql(connection));
builder.Services.AddScoped<IBranchAccess,BranchAccess>();
builder.Services.AddScoped<IPlatformTransactions,PlatformTransactions>();
builder.Services.AddAuthentication("Session").AddScheme<AuthenticationSchemeOptions,SessionAuthentication>("Session",_=>{});
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
ICafeModule[] modules = []; // W04 explicit registration only; business features disabled
foreach(var module in modules) module.Register(builder.Services);
var app = builder.Build();
app.UseExceptionHandler();
app.UseAuthentication();
app.UseAuthorization();
if (args.Contains("--migrate"))
{
 await using var scope = app.Services.CreateAsyncScope();
 var db = scope.ServiceProvider.GetRequiredService<CafeDbContext>();
 await db.Database.MigrateAsync();
 return;
}
app.MapGet("/health/live",()=>Results.Ok(new {status="live"}));
app.MapGet("/health/ready",async (CafeDbContext db,CancellationToken ct)=> await db.Database.CanConnectAsync(ct) && !(await db.Database.GetPendingMigrationsAsync(ct)).Any() ? Results.Ok(new {status="ready"}) : Results.StatusCode(503));
if(app.Environment.IsDevelopment()) app.MapOpenApi();
var api = app.MapGroup("/api/v1").RequireAuthorization();
api.MapGet("/platform/access/{branchId:guid}/{feature}/{action}",async (Guid branchId,string feature,string action,HttpContext context,IBranchAccess access,CancellationToken ct) =>
{
 if (!Guid.TryParse(context.User.FindFirst("session_id")?.Value,out var session)) return Results.Unauthorized();
 return await access.RequireAsync(session,branchId,feature,action,ct) is null ? Results.Forbid() : Results.Ok();
});
foreach(var module in modules) module.Map(api);
app.Run();
public partial class Program { }
