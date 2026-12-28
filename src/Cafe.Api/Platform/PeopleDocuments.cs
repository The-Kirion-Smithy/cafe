#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Net;
using Npgsql;
namespace Cafe.Api.Platform;
public static class PeopleDocuments
{
 static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
 public sealed record Envelope<T>(Guid SourceId,string Key,T Command);
 public sealed record Employee(Guid EmployeeId,Guid ActorId,string EmployeeCode,string DisplayName,bool Active,long? ExpectedVersion);
 public sealed record Roster(Guid RosterId,Guid EmployeeId,DateTimeOffset StartsAt,DateTimeOffset EndsAt,bool Cancelled,long? ExpectedVersion);
 public sealed record Punch(Guid AttendanceId);
 public sealed record Correction(Guid CorrectionId,Guid AttendanceId,DateTimeOffset ProposedIn,DateTimeOffset ProposedOut,string Reason);
 public sealed record Decision(Guid CorrectionId,bool Approved,string Reason);
 public sealed record Incident(Guid IncidentId,Guid EmployeeId,string Category,string Description);
 public sealed record Issue(Guid DocumentId,string Kind,Guid SourceId,string Series);
 public sealed record VoidDocument(Guid DocumentId,string Reason);
 public sealed record Print(Guid PrintId,Guid DocumentId,string Reason);
 static string Bounded(string? s,int max)=>!string.IsNullOrWhiteSpace(s)&&s.Trim().Length<=max?s.Trim():throw new ArgumentException();
 static async Task<bool> Exists(PlatformWork w,FormattableString sql,CancellationToken t)=>await w.Db.Database.SqlQuery<bool>(sql).SingleAsync(t);
 static async Task Change(PlatformWork w,FormattableString sql,CancellationToken t)
 {if(await w.Db.Database.ExecuteSqlInterpolatedAsync(sql,t)!=1)throw new InvalidOperationException();}
 static async Task<IResult> Safe(Func<Task<IResult>> work)
 {
  try{return await work();}
  catch(UnauthorizedAccessException){return Results.Forbid();}
  catch(ArgumentException){return Results.BadRequest(new{code="invalid_command"});}
  catch(MutationConflictException){return Results.Conflict(new{code="mutation_conflict"});}
  catch(InvalidOperationException){return Results.Conflict(new{code="state_conflict"});}
  catch(PostgresException e) when(e.SqlState is "23505" or "23503" or "23514" or "23P01" or "40001" or "40P01" or "P0001"){return Results.Conflict(new{code="transaction_conflict"});}
 }
 static async Task<BranchScope?> Scope(HttpContext h,IBranchAccess a,Guid b,string f,string action,CancellationToken t)
 =>Guid.TryParse(h.User.FindFirst("session_id")?.Value,out var s)?await a.RequireAsync(s,b,f,action,t):null;
 static void Write<T>(RouteGroupBuilder g,string feature,string path,string action,Func<T,Guid> id,Func<PlatformWork,T,CancellationToken,Task<object>> work) where T:class
 {
  g.MapPost("/"+path,(Guid branchId,Envelope<T> body,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,feature,action,ct);if(scope is null)return Results.Forbid();
   if(body.Command is null||id(body.Command)==Guid.Empty)return Results.BadRequest();
   var resource=id(body.Command).ToString("D");
   var result=await tx.ExecuteMutationAsync(scope,new(path,body.Key,body.SourceId,resource,Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body.Command,Json)))),async(w,t)=>{
    var value=await work(w,body.Command,t);
    // No personal details in the shared outbox.
    await w.AppendEventAsync(feature+"."+path,JsonSerializer.Serialize(new{resourceId=resource},Json),t);
    return JsonSerializer.Serialize(value,Json);
   },ct);
   return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
  }));
 }
 static void Read(RouteGroupBuilder g,string feature,string path,string action,Func<PlatformWork,FormattableString> sql)
 {
  g.MapGet("/"+path,(Guid branchId,HttpContext h,IBranchAccess a,IPlatformTransactions tx,CancellationToken ct)=>Safe(async()=>{
   var scope=await Scope(h,a,branchId,feature,action,ct);if(scope is null)return Results.Forbid();
   return await tx.ExecuteAsync(scope,async(w,t)=>Results.Json(JsonSerializer.Deserialize<JsonElement>(await w.Db.Database.SqlQuery<string>(sql(w)).SingleAsync(t))),ct);
  }));
 }
 static async Task<Guid> Self(PlatformWork w,CancellationToken t){var id=await w.Db.Database.SqlQuery<Guid>($"SELECT employee_id AS \"Value\" FROM platform_employee WHERE branch_id={w.Scope.BranchId} AND actor_id={w.Scope.ActorId} AND active").SingleOrDefaultAsync(t);return id!=Guid.Empty?id:throw new UnauthorizedAccessException();}
 // Use exactly the same canonical renderer for a new copy and replay verification.
 static byte[] Render(string content)
 {
   var html="<!doctype html><html><head><meta charset=\"utf-8\"><title>Internal record</title><style>@page{size:A4;margin:15mm}body{font:12pt sans-serif}pre{white-space:pre-wrap;overflow-wrap:anywhere}</style></head><body><h1>INTERNAL RECORD — NON-FISCAL</h1><p>Not a tax invoice or receipt. No physical print attestation.</p><pre>"+WebUtility.HtmlEncode(content)+"</pre></body></html>";
   return Encoding.UTF8.GetBytes(html);
 }
 static async Task<string?> EligibleContent(PlatformWork w,Guid documentId,bool requireActive,CancellationToken t)
 {
  var b=w.Scope.BranchId;
  // Closed key sets and source identity: no legacy whole-row snapshots or additional fields.
  return await w.Db.Database.SqlQuery<string>($"""
   SELECT jsonb_build_object('kind',kind,'series',series,'number',number,'snapshot',snapshot_json::jsonb)::text AS "Value"
   FROM platform_document d WHERE branch_id={b} AND document_id={documentId}
   AND snapshot_json::jsonb->>'projection'='procurement-v1'
   AND CASE kind
    WHEN 'PR' THEN snapshot_json::jsonb ?& ARRAY['projection','requestId','supplierId','locationId','itemId','quantity','ceilingCentavos','state'] AND (snapshot_json::jsonb-ARRAY['projection','requestId','supplierId','locationId','itemId','quantity','ceilingCentavos','state'])=jsonb_build_object() AND snapshot_json::jsonb->>'requestId'=source_id::text
    WHEN 'PO' THEN snapshot_json::jsonb ?& ARRAY['projection','orderId','requestId','supplierId','locationId','itemId','quantity','totalCentavos'] AND (snapshot_json::jsonb-ARRAY['projection','orderId','requestId','supplierId','locationId','itemId','quantity','totalCentavos'])=jsonb_build_object() AND snapshot_json::jsonb->>'orderId'=source_id::text
    WHEN 'RR' THEN snapshot_json::jsonb ?& ARRAY['projection','receiptId','orderId','supplierId','quantity','costCentavos','businessDate'] AND (snapshot_json::jsonb-ARRAY['projection','receiptId','orderId','supplierId','quantity','costCentavos','businessDate'])=jsonb_build_object() AND snapshot_json::jsonb->>'receiptId'=source_id::text
    ELSE false END
   AND (NOT {requireActive} OR NOT EXISTS(SELECT 1 FROM platform_document_void v WHERE v.branch_id=d.branch_id AND v.document_id=d.document_id))
   """).SingleOrDefaultAsync(t);
 }
 internal static async Task RequireEligibleReplay(PlatformWork w,MutationIdentity identity,MutationReceipt prior,CancellationToken t)
 {
  // The generic transaction has already rechecked live document and source-read permissions
  // and all receipt identity fields. Never return historic bytes without reconstructing them.
  if(!Guid.TryParseExact(identity.Resource,"D",out var resource))throw new UnauthorizedAccessException();
  try
  {
   using var parsed=JsonDocument.Parse(prior.Result);var row=parsed.RootElement;
   if(identity.Operation=="reprint")
   {
    var doc=row.GetProperty("documentId").GetGuid();var b=w.Scope.BranchId;
    var content=await EligibleContent(w,doc,true,t);
    if(content is null)throw new UnauthorizedAccessException();
    var bytes=Render(content);var digest=Convert.ToHexString(SHA256.HashData(bytes));
    if(!await Exists(w,$"SELECT EXISTS(SELECT 1 FROM platform_document_print WHERE branch_id={b} AND print_id={resource} AND document_id={doc} AND actor={w.Scope.ActorId} AND sha256={digest}) AS \"Value\"",t))throw new UnauthorizedAccessException();
    var expected=JsonSerializer.Serialize(new{printId=resource,documentId=doc,sha256=digest,mediaType="text/html",base64=Convert.ToBase64String(bytes)},Json);
    if(!string.Equals(expected,prior.Result,StringComparison.Ordinal))throw new UnauthorizedAccessException();
   }
   else if(identity.Operation is "issue" or "void")
   {
    var content=await EligibleContent(w,resource,false,t);
    if(content is null)throw new UnauthorizedAccessException();
    using var current=JsonDocument.Parse(content);var d=current.RootElement;
    var expected=identity.Operation=="issue"
     ?JsonSerializer.Serialize(new{documentId=resource,series=d.GetProperty("series").GetString(),number=d.GetProperty("number").GetInt64(),classification="INTERNAL NON-FISCAL"},Json)
     :JsonSerializer.Serialize(new{documentId=resource,state="Voided",financialEffect=false},Json);
    if(!string.Equals(expected,prior.Result,StringComparison.Ordinal))throw new UnauthorizedAccessException();
   }
   else throw new UnauthorizedAccessException();
  }
  catch(Exception e) when(e is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
  {throw new UnauthorizedAccessException("Document receipt is not eligible for replay.");}
 }
 public static void Map(RouteGroupBuilder q)
 {
  var p=q.MapGroup("/people");
  Write<Employee>(p,"people","employee-save","employee.manage",c=>c.EmployeeId,async(w,c,t)=>{
   var b=w.Scope.BranchId;var code=Bounded(c.EmployeeCode,40);var name=Bounded(c.DisplayName,120);
   if(!await Exists(w,$"SELECT EXISTS(SELECT 1 FROM branch_members m JOIN named_users u ON u.\"Id\"=m.\"ActorId\" WHERE m.\"BranchId\"={b} AND m.\"ActorId\"={c.ActorId} AND m.\"Enabled\") AS \"Value\"",t))throw new UnauthorizedAccessException();
   if(c.ExpectedVersion is null)await Change(w,$"INSERT INTO platform_employee VALUES({b},{c.EmployeeId},{c.ActorId},{code},{name},{c.Active},0)",t);
   else await Change(w,$"UPDATE platform_employee SET employee_code={code},display_name={name},active={c.Active},version=version+1 WHERE branch_id={b} AND employee_id={c.EmployeeId} AND actor_id={c.ActorId} AND version={c.ExpectedVersion} AND ({c.Active} OR NOT EXISTS(SELECT 1 FROM platform_attendance a WHERE a.branch_id={b} AND a.employee_id={c.EmployeeId} AND a.clock_out IS NULL))",t);
   return new{c.EmployeeId,version=c.ExpectedVersion is long v?v+1:0};
  });
  Read(p,"people","employees","employee.read",w=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT employee_id AS "employeeId",actor_id AS "actorId",employee_code AS "employeeCode",display_name AS "displayName",active,version FROM platform_employee WHERE branch_id={w.Scope.BranchId} ORDER BY employee_code LIMIT 200) q
   """);
  Write<Roster>(p,"people","roster-save","employee.manage",c=>c.RosterId,async(w,c,t)=>{
   var b=w.Scope.BranchId;if(c.EndsAt<=c.StartsAt||c.EndsAt-c.StartsAt>TimeSpan.FromHours(24))throw new ArgumentException();
   if(c.ExpectedVersion is null){if(c.Cancelled)throw new ArgumentException();await Change(w,$"INSERT INTO platform_roster SELECT {b},{c.RosterId},{c.EmployeeId},{c.StartsAt.ToUniversalTime()},{c.EndsAt.ToUniversalTime()},false,0 FROM platform_employee WHERE branch_id={b} AND employee_id={c.EmployeeId} AND active",t);}
   else await Change(w,$"UPDATE platform_roster SET starts_at={c.StartsAt.ToUniversalTime()},ends_at={c.EndsAt.ToUniversalTime()},cancelled={c.Cancelled},version=version+1 WHERE branch_id={b} AND roster_id={c.RosterId} AND employee_id={c.EmployeeId} AND version={c.ExpectedVersion} AND NOT cancelled AND starts_at>now()",t);
   return new{c.RosterId,version=c.ExpectedVersion is long v?v+1:0};
  });
  Read(p,"people","rosters","employee.read",w=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT roster_id AS "rosterId",employee_id AS "employeeId",starts_at AS "startsAt",ends_at AS "endsAt",cancelled,version FROM platform_roster WHERE branch_id={w.Scope.BranchId} ORDER BY starts_at DESC LIMIT 200) q
   """);
  Write<Punch>(p,"people","clock-in","attendance.self",c=>c.AttendanceId,async(w,c,t)=>{
   var e=await Self(w,t);await Change(w,$"INSERT INTO platform_attendance VALUES({w.Scope.BranchId},{c.AttendanceId},{e},now(),NULL,0)",t);return new{c.AttendanceId,state="Open"};
  });
  Write<Punch>(p,"people","clock-out","attendance.self",c=>c.AttendanceId,async(w,c,t)=>{
   var e=await Self(w,t);await Change(w,$"UPDATE platform_attendance SET clock_out=now(),version=1 WHERE branch_id={w.Scope.BranchId} AND attendance_id={c.AttendanceId} AND employee_id={e} AND clock_out IS NULL",t);return new{c.AttendanceId,state="Closed"};
  });
  FormattableString Attendance(PlatformWork w,bool self)=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT a.attendance_id AS "attendanceId",a.employee_id AS "employeeId",a.clock_in AS "clockIn",a.clock_out AS "clockOut",coalesce(c.proposed_in,a.clock_in) AS "effectiveIn",coalesce(c.proposed_out,a.clock_out) AS "effectiveOut",a.version FROM platform_attendance a JOIN platform_employee e USING(branch_id,employee_id) LEFT JOIN platform_attendance_decision d ON d.branch_id=a.branch_id AND d.attendance_id=a.attendance_id AND d.approved LEFT JOIN platform_attendance_correction c ON c.branch_id=d.branch_id AND c.correction_id=d.correction_id WHERE a.branch_id={w.Scope.BranchId} AND (NOT {self} OR e.actor_id={w.Scope.ActorId}) ORDER BY a.clock_in DESC LIMIT 200) q
   """;
  Read(p,"people","my-attendance","attendance.self",w=>Attendance(w,true));
  Read(p,"people","attendance","attendance.manage",w=>Attendance(w,false));
  Write<Correction>(p,"people","correction-request","attendance.self",c=>c.CorrectionId,async(w,c,t)=>{
   var e=await Self(w,t);var reason=Bounded(c.Reason,500);
   if(c.ProposedOut<=c.ProposedIn||c.ProposedOut>DateTimeOffset.UtcNow||c.ProposedOut-c.ProposedIn>TimeSpan.FromHours(24))throw new ArgumentException();
   await Change(w,$"INSERT INTO platform_attendance_correction SELECT {w.Scope.BranchId},{c.CorrectionId},{c.AttendanceId},{w.Scope.ActorId},{c.ProposedIn.ToUniversalTime()},{c.ProposedOut.ToUniversalTime()},{reason},now() FROM platform_attendance WHERE branch_id={w.Scope.BranchId} AND attendance_id={c.AttendanceId} AND employee_id={e} AND clock_out IS NOT NULL",t);
   return new{c.CorrectionId,state="Pending"};
  });
  Read(p,"people","corrections","attendance.approve",w=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT c.correction_id AS "correctionId",c.attendance_id AS "attendanceId",c.requested_by AS "requestedBy",c.proposed_in AS "proposedIn",c.proposed_out AS "proposedOut",c.reason,d.approved,d.approved_by AS "approvedBy" FROM platform_attendance_correction c LEFT JOIN platform_attendance_decision d USING(branch_id,correction_id) WHERE c.branch_id={w.Scope.BranchId} AND c.requested_by<>{w.Scope.ActorId} ORDER BY c.created_at DESC LIMIT 200) q
   """);
  Write<Decision>(p,"people","correction-decide","attendance.approve",c=>c.CorrectionId,async(w,c,t)=>{
   var reason=Bounded(c.Reason,500);
   await Change(w,$"INSERT INTO platform_attendance_decision SELECT branch_id,correction_id,attendance_id,{w.Scope.ActorId},{c.Approved},{reason},now() FROM platform_attendance_correction WHERE branch_id={w.Scope.BranchId} AND correction_id={c.CorrectionId} AND requested_by<>{w.Scope.ActorId}",t);
   return new{c.CorrectionId,c.Approved};
  });
  Write<Incident>(p,"people","incident-record","incident.write",c=>c.IncidentId,async(w,c,t)=>{
   await Change(w,$"INSERT INTO platform_incident VALUES({w.Scope.BranchId},{c.IncidentId},{c.EmployeeId},{w.Scope.ActorId},{Bounded(c.Category,80)},{Bounded(c.Description,1000)},now())",t);return new{c.IncidentId};
  });
  Read(p,"people","incidents","incident.read",w=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT incident_id AS "incidentId",employee_id AS "employeeId",reported_by AS "reportedBy",category,description,created_at AS "createdAt" FROM platform_incident WHERE branch_id={w.Scope.BranchId} ORDER BY created_at DESC LIMIT 200) q
   """);
  var d=q.MapGroup("/documents");
  Write<Issue>(d,"documents","issue","issue",c=>c.DocumentId,async(w,c,t)=>{
   var b=w.Scope.BranchId;var series=Bounded(c.Series,20).ToUpperInvariant();if(!series.All(x=>char.IsAsciiLetterOrDigit(x)||x=='-'))throw new ArgumentException();
   // Exact branch source, never caller-provided amounts or snapshots.
   FormattableString source=c.Kind switch{
    "PR"=>$"SELECT jsonb_build_object('projection','procurement-v1','requestId',request_id,'supplierId',supplier_id,'locationId',location_id,'itemId',item_id,'quantity',quantity,'ceilingCentavos',ceiling_centavos,'state',state)::text AS \"Value\" FROM erp_purchase_request WHERE branch_id={b} AND request_id={c.SourceId}",
    "PO"=>$"SELECT jsonb_build_object('projection','procurement-v1','orderId',order_id,'requestId',request_id,'supplierId',supplier_id,'locationId',location_id,'itemId',item_id,'quantity',ordered_qty,'totalCentavos',total_centavos)::text AS \"Value\" FROM erp_purchase_order WHERE branch_id={b} AND order_id={c.SourceId}",
    "RR"=>$"SELECT jsonb_build_object('projection','procurement-v1','receiptId',receipt_id,'orderId',order_id,'supplierId',supplier_id,'quantity',quantity,'costCentavos',cost_centavos,'businessDate',business_date)::text AS \"Value\" FROM erp_receiving_report WHERE branch_id={b} AND receipt_id={c.SourceId}",
    _=>throw new ArgumentException()};
   var snapshot=await w.Db.Database.SqlQuery<string>(source).SingleAsync(t);
   var number=await w.Db.Database.SqlQuery<long>($"SELECT coalesce(max(number),0)+1 AS \"Value\" FROM platform_document WHERE branch_id={b} AND series={series}").SingleAsync(t);
   await Change(w,$"INSERT INTO platform_document VALUES({b},{c.DocumentId},{c.Kind},{c.SourceId},{series},{number},{snapshot},{w.Scope.ActorId},now())",t);
   return new{c.DocumentId,series,number,classification="INTERNAL NON-FISCAL"};
  });
  Read(d,"documents","registry","read",w=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT d.document_id AS "documentId",kind,source_id AS "sourceId",series,number,issued_at AS "issuedAt",CASE WHEN v.document_id IS NULL THEN 'Issued' ELSE 'Voided' END AS state FROM platform_document d LEFT JOIN platform_document_void v USING(branch_id,document_id) WHERE d.branch_id={w.Scope.BranchId} ORDER BY d.issued_at DESC LIMIT 200) q
   """);
  Write<VoidDocument>(d,"documents","void","void",c=>c.DocumentId,async(w,c,t)=>{
   await Change(w,$"INSERT INTO platform_document_void VALUES({w.Scope.BranchId},{c.DocumentId},{w.Scope.ActorId},{Bounded(c.Reason,500)},now())",t);
   return new{c.DocumentId,state="Voided",financialEffect=false};
  });
  Write<Print>(d,"documents","reprint","reprint",c=>c.PrintId,async(w,c,t)=>{
   var b=w.Scope.BranchId;var reason=Bounded(c.Reason,500);
   var content=await EligibleContent(w,c.DocumentId,true,t)??throw new InvalidOperationException();
   var bytes=Render(content);var digest=Convert.ToHexString(SHA256.HashData(bytes));
   await Change(w,$"INSERT INTO platform_document_print VALUES({b},{c.PrintId},{c.DocumentId},{w.Scope.ActorId},{reason},{digest},now())",t);
   return new{c.PrintId,c.DocumentId,sha256=digest,mediaType="text/html",base64=Convert.ToBase64String(bytes)};
  });
  Read(d,"documents","prints","read",w=>$"""
   SELECT coalesce(jsonb_agg(to_jsonb(q)),'[]'::jsonb)::text AS "Value" FROM (SELECT print_id AS "printId",document_id AS "documentId",actor,reason,sha256,created_at AS "createdAt" FROM platform_document_print WHERE branch_id={w.Scope.BranchId} ORDER BY created_at DESC LIMIT 200) q
   """);
 }
}
#endif
