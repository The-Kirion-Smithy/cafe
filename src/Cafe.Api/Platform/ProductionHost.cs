using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;
namespace Cafe.Api.Platform;
public static class ProductionHost
{
 public static void Configure(WebApplicationBuilder builder)
 {
#if !CAFE_QUALIFICATION_HOST && !CAFE_OPERATIONAL_BUSINESS
  if(builder.Configuration["CAFE_HOST_MODE"]!="production")return;
  var origin=builder.Configuration["CAFE_PUBLIC_ORIGIN"];
  if(!Uri.TryCreate(origin,UriKind.Absolute,out var u)||u.Scheme!="https"||u.AbsolutePath!="/"||u.Query!=""||u.Fragment!=""||u.UserInfo!="")throw new InvalidOperationException("Explicit HTTPS origin required");
  var keyDir=builder.Configuration["CAFE_DATA_PROTECTION_DIR"];
  if(string.IsNullOrWhiteSpace(keyDir)||!Path.IsPathFullyQualified(keyDir)||!Directory.Exists(keyDir))throw new InvalidOperationException("Existing absolute Data Protection directory required");
  if(string.IsNullOrWhiteSpace(builder.Configuration["Kestrel:Certificates:Default:Path"]))throw new InvalidOperationException("Explicit server certificate required");
  builder.Services.AddDataProtection().SetApplicationName("Cafe.Api").PersistKeysToFileSystem(new DirectoryInfo(keyDir));
#endif
 }
 public static void Use(WebApplication app)
 {
#if !CAFE_QUALIFICATION_HOST && !CAFE_OPERATIONAL_BUSINESS
  var production=app.Configuration["CAFE_HOST_MODE"]=="production";
  var origin=production?new Uri(app.Configuration["CAFE_PUBLIC_ORIGIN"]!):null;
  app.Use(async(context,next)=>{
   if(!context.Request.IsHttps)
   {
    // Local readiness only; credentials, session cookies and operations never accepted over cleartext.
    if(context.Connection.RemoteIpAddress is not { } ip||!System.Net.IPAddress.IsLoopback(ip)||context.Request.Path.Value is not ("/health/live" or "/health/ready"))
    {context.Response.StatusCode=426;return;}
   }
   if(origin is not null&&context.Request.IsHttps&&!string.Equals(context.Request.Host.Value,origin.Authority,StringComparison.OrdinalIgnoreCase))
   {context.Response.StatusCode=400;return;}
   context.Response.Headers["X-Content-Type-Options"]="nosniff";
   context.Response.Headers["Referrer-Policy"]="no-referrer";
   context.Response.Headers["X-Frame-Options"]="DENY";
   if(context.Request.IsHttps&&production)context.Response.Headers["Strict-Transport-Security"]="max-age=31536000";
   await next();
  });
  var path=app.Configuration["CAFE_WEB_ROOT"];
  if(string.IsNullOrWhiteSpace(path))return;
  if(!production||!Path.IsPathFullyQualified(path)||!File.Exists(Path.Combine(path,"index.html"))||!File.Exists(Path.Combine(path,".cafe-ordinary-bundle")))throw new InvalidOperationException("Only explicitly built ordinary web bundle may be served");
  var provider=new PhysicalFileProvider(path);
  app.UseDefaultFiles(new DefaultFilesOptions{FileProvider=provider});
  app.UseStaticFiles(new StaticFileOptions{FileProvider=provider,OnPrepareResponse=c=>c.Context.Response.Headers.CacheControl="no-store"});
#endif
 }
}
