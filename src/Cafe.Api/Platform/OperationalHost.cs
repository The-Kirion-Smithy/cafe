using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.FileProviders;

namespace Cafe.Api.Platform;

// This profile is compiled independently of the synthetic qualification host.
// Configuration is checked before listening; database and route admission are
// checked separately by OperationalDatabase and OperationalRoutes.
public static class OperationalHost
{
 public static void Configure(WebApplicationBuilder builder,string[] args)
 {
#if CAFE_OPERATIONAL_BUSINESS
  if(args.Contains("--migrate")||args.Contains("--bootstrap-owner")||args.Contains("--inspect-contract")||args.Contains("--verify-operational-db"))return;
  if(!builder.Environment.IsEnvironment("Operational")||builder.Configuration["CAFE_HOST_MODE"]!="operational"||
     builder.Configuration["CAFE_QUALIFICATION_ACK"] is not null||builder.Configuration["CAFE_OPERATIONAL_STAGING_ACK"] is not null||
     builder.Configuration["CAFE_QUALIFICATION_TERMINAL"] is not null)
   throw new InvalidOperationException("Operational host requires its distinct profile and no synthetic configuration.");
  var origin=Origin(builder.Configuration);
  var bind=builder.Configuration["CAFE_BIND_URL"];
  if(!Uri.TryCreate(bind,UriKind.Absolute,out var listen)||listen.Scheme!="https"||listen.AbsolutePath!="/"||listen.Query!=""||listen.Fragment!="")
   throw new InvalidOperationException("Operational HTTPS bind URL required.");
  if(string.IsNullOrWhiteSpace(builder.Configuration["Kestrel:Certificates:Default:Path"]))
   throw new InvalidOperationException("Operational server certificate required.");
  var keys=builder.Configuration["CAFE_DATA_PROTECTION_DIR"];
  if(string.IsNullOrWhiteSpace(keys)||!Path.IsPathFullyQualified(keys)||!Directory.Exists(keys))
   throw new InvalidOperationException("Existing absolute operational key directory required.");
  builder.Services.AddDataProtection().SetApplicationName("Cafe.Api.Operational").PersistKeysToFileSystem(new DirectoryInfo(keys));
  builder.WebHost.UseUrls(listen.ToString());
#endif
 }

 public static void Use(WebApplication app,string[] args)
 {
#if CAFE_OPERATIONAL_BUSINESS
  if(args.Contains("--migrate")||args.Contains("--bootstrap-owner")||args.Contains("--inspect-contract")||args.Contains("--verify-operational-db"))return;
  if(app.Configuration["CAFE_HOST_MODE"]!="operational")return;
  var origin=Origin(app.Configuration);
  app.Use(async(context,next)=>{
   if(!context.Request.IsHttps){context.Response.StatusCode=426;return;}
   if(!string.Equals(context.Request.Host.Value,origin.Authority,StringComparison.OrdinalIgnoreCase))
   {context.Response.StatusCode=400;return;}
   context.Response.Headers["X-Content-Type-Options"]="nosniff";
   context.Response.Headers["Referrer-Policy"]="no-referrer";
   context.Response.Headers["X-Frame-Options"]="DENY";
   context.Response.Headers["Strict-Transport-Security"]="max-age=31536000";
   await next();
  });
  var root=app.Configuration["CAFE_WEB_ROOT"];
  if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root)||
     !File.Exists(Path.Combine(root,"index.html"))||!File.Exists(Path.Combine(root,".cafe-operational-bundle"))||
     File.Exists(Path.Combine(root,".cafe-ordinary-bundle")))
   throw new InvalidOperationException("Explicit operational SPA bundle required.");
  var files=new PhysicalFileProvider(root);
  app.UseDefaultFiles(new DefaultFilesOptions{FileProvider=files});
  app.UseStaticFiles(new StaticFileOptions{FileProvider=files,OnPrepareResponse=c=>c.Context.Response.Headers.CacheControl="no-store"});
#endif
 }

#if CAFE_OPERATIONAL_BUSINESS
 private static Uri Origin(IConfiguration config)
 {
  if(!Uri.TryCreate(config["CAFE_PUBLIC_ORIGIN"],UriKind.Absolute,out var origin)||origin.Scheme!="https"||
     origin.AbsolutePath!="/"||origin.Query!=""||origin.Fragment!=""||origin.UserInfo!="")
   throw new InvalidOperationException("Explicit operational HTTPS origin required.");
  return origin;
 }
#endif
}
