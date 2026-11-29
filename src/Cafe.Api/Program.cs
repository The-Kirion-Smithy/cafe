using Cafe.Api.Persistence;
using Cafe.Api.Platform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
var builder = WebApplication.CreateBuilder(args.Where(a => a != "--migrate").ToArray());
var connection = builder.Configuration.GetConnectionString("Cafe") ?? throw new InvalidOperationException("ConnectionStrings:Cafe required");
builder.Services.AddDbContext<CafeDbContext>(o => o.UseNpgsql(connection));
builder.Services.AddScoped<IBranchAccess,BranchAccess>();
builder.Services.AddScoped<IPlatformTransactions,PlatformTransactions>();
builder.Services.AddAuthentication("Session").AddScheme<AuthenticationSchemeOptions,SessionAuthentication>("Session",_=>{});
builder.Services.AddAuthorization();
builder.Services.AddProblemDetails();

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

var api = app.MapGroup("/api/v1").RequireAuthorization();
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
 var page=await db.Outbox.AsNoTracking().Where(e=>e.BranchId==branchId && e.Sequence>after).OrderBy(e=>e.Sequence).Take(100).ToListAsync(ct);
 if(page.Count>0 && page[0].Sequence!=after+1) return Results.Conflict(new {code="cursor_gap"});
 return Results.Ok(new {events=page,next=page.Count==0?after:page[^1].Sequence});
});
foreach(var module in modules) module.Map(api);
app.Run();
public partial class Program { }
