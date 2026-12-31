using Microsoft.EntityFrameworkCore;
namespace Cafe.Api.Platform;
// Request-scoped typed context captured only after the actual Sales approval operation succeeds.
public sealed class ApprovalContext
{
 public sealed record Detail(Guid ApprovalId,Guid ShiftId,long ShiftVersion,string Reason,Guid? OperationId=null,string? Kind=null,long? Amount=null);
 public Detail? Pending {get;set;}
 public async Task RecordAsync(PlatformWork w,CancellationToken ct)
 {
  if(Pending is not { } d)return;
  var action=d.OperationId.HasValue?"cash-operation":w.Scope.Action=="approve_void"?"void":"close";
  var expectedScopeAction=action=="close"?"approve-close":action=="void"?"approve_void":"approve-cash-operation";
  if(w.Scope.Feature!="sales"||w.Scope.Action!=expectedScopeAction)throw new InvalidOperationException("Approval context scope mismatch");
  var n=action=="void"
   ? await w.Db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT INTO sales_approval_context(branch_id,approval_id,shift_version,reason,operation_id,kind,amount_centavos)
    SELECT a.branch_id,a.approval_id,{d.ShiftVersion},{d.Reason.Trim()},{d.OperationId},{d.Kind},{d.Amount}
    FROM sales_approval a JOIN sales_order o ON o.branch_id=a.branch_id AND o.sale_id=a.sale_id
    WHERE a.branch_id={w.Scope.BranchId} AND a.approval_id={d.ApprovalId} AND a.sale_id={d.ShiftId} AND a.action='void'
    AND a.approved_by={w.Scope.ActorId} AND a.approved_session_id={w.Scope.SessionId} AND o.version={d.ShiftVersion}
    """,ct)
   : action=="close"
    ? await w.Db.Database.ExecuteSqlInterpolatedAsync($"""
     INSERT INTO sales_approval_context(branch_id,approval_id,shift_version,reason,operation_id,kind,amount_centavos)
     SELECT a.branch_id,a.approval_id,{d.ShiftVersion},{d.Reason.Trim()},{d.OperationId},{d.Kind},{d.Amount}
     FROM sales_approval a JOIN sales_count sc ON sc.branch_id=a.branch_id AND sc.shift_id=a.shift_id AND sc.count_version={d.ShiftVersion}
     WHERE a.branch_id={w.Scope.BranchId} AND a.approval_id={d.ApprovalId} AND a.shift_id={d.ShiftId} AND a.action='close'
     AND a.approved_by={w.Scope.ActorId} AND a.approved_session_id={w.Scope.SessionId}
     """,ct)
    : await w.Db.Database.ExecuteSqlInterpolatedAsync($"""
     INSERT INTO sales_approval_context(branch_id,approval_id,shift_version,reason,operation_id,kind,amount_centavos)
     SELECT a.branch_id,a.approval_id,{d.ShiftVersion},{d.Reason.Trim()},{d.OperationId},{d.Kind},{d.Amount}
     FROM sales_approval a JOIN sales_shift s USING(branch_id,shift_id)
     WHERE a.branch_id={w.Scope.BranchId} AND a.approval_id={d.ApprovalId} AND a.shift_id={d.ShiftId} AND a.action={action}
     AND a.approved_by={w.Scope.ActorId} AND a.approved_session_id={w.Scope.SessionId} AND s.version={d.ShiftVersion}
     """,ct);
  if(n!=1)throw new InvalidOperationException("Approval context does not match persisted approval");
 }
}
