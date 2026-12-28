using System.Runtime.CompilerServices;
using Cafe.Api.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
public sealed class PlatformHub(IServiceScopeFactory factory):Hub
{
 public async IAsyncEnumerable<long> Watch(Guid branchId,[EnumeratorCancellation] CancellationToken ct)
 {
  if(!Guid.TryParse(Context.User?.FindFirst("session_id")?.Value,out var session))throw new HubException("Denied");
  long last=-1;
  while(!ct.IsCancellationRequested)
  {
   await using var scope=factory.CreateAsyncScope();
   var access=scope.ServiceProvider.GetRequiredService<IBranchAccess>();
   if(await access.RequireAsync(session,branchId,"platform","outbox.read",ct)is null)throw new HubException("Denied");
   var db=scope.ServiceProvider.GetRequiredService<CafeDbContext>();
   var high=await db.Outbox.Where(x=>x.BranchId==branchId).MaxAsync(x=>(long?)x.Sequence,ct)??0;
   if(high!=last){last=high;yield return high;}
   await Task.Delay(TimeSpan.FromSeconds(2),ct);
  }
 }
}
