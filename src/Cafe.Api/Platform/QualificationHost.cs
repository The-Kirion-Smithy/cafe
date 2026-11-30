using Npgsql;
using Microsoft.Extensions.FileProviders;
namespace Cafe.Api.Platform;
public static class QualificationHost
{
 public const string EnvironmentName="Qualification";
 public static void Configure(WebApplicationBuilder builder,string connection)
 {
#if CAFE_QUALIFICATION_HOST
  var cs=new NpgsqlConnectionStringBuilder(connection);
  if(!builder.Environment.IsEnvironment(EnvironmentName)||builder.Configuration["CAFE_QUALIFICATION_ACK"]!="synthetic-only"||
     cs.Host is not ("localhost" or "127.0.0.1")||cs.Database!="cafe_qualification"||cs.Username!="cafe"||cs.Password!="synthetic_ci_only")
   throw new InvalidOperationException("Qualification binary requires isolated loopback synthetic database and explicit environment.");
  builder.WebHost.UseUrls("https://localhost:5443");
#else
  if(builder.Environment.IsEnvironment(EnvironmentName)||builder.Configuration["CAFE_QUALIFICATION_ACK"] is not null)
   throw new InvalidOperationException("Ordinary binary cannot host qualification routes.");
#endif
 }
 public static void StaticWeb(WebApplication app)
 {
#if CAFE_QUALIFICATION_HOST
  app.Use(async (context,next)=>{
   var remote=context.Connection.RemoteIpAddress;
   if(remote is null||!System.Net.IPAddress.IsLoopback(remote)||!context.Request.IsHttps)
   {context.Response.StatusCode=403;return;}
   await next();
  });
  var path=app.Configuration["CAFE_QUALIFICATION_WEB_ROOT"];
  if(string.IsNullOrWhiteSpace(path))return;
  var root=Path.GetFullPath(path);
  if(!File.Exists(Path.Combine(root,"index.html")))throw new InvalidOperationException("Built web index missing");
  var provider=new PhysicalFileProvider(root);
  app.UseDefaultFiles(new DefaultFilesOptions{FileProvider=provider});
  app.UseStaticFiles(new StaticFileOptions{FileProvider=provider});
#endif
 }
}
