using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cafe.Api.Platform;
namespace Cafe.Api.Modules.Sales;

public sealed record PublishChannelPolicy(Guid SourceId,Guid VariantId,Guid RevisionId,Guid? ExpectedRevisionId,bool CounterEnabled,bool DineInEnabled,bool TakeoutEnabled,bool DeliveryEnabled,string KitchenStation);
public sealed record ChannelPolicyRow(Guid VariantId,Guid RevisionId,bool CounterEnabled,bool DineInEnabled,bool TakeoutEnabled,bool DeliveryEnabled,string KitchenStation);
public sealed record ParkOrderDraft(Guid SourceId,Guid DraftId,long? ExpectedVersion,string Channel,string? TableLabel,string? Notes,IReadOnlyList<CartLine> Lines);
public sealed record CloseOrderDraft(Guid SourceId,Guid DraftId,long ExpectedVersion,string NextState);
public sealed record OrderDraftRow(Guid DraftId,string Channel,string? TableLabel,string? Notes,string State,long Version,Guid CreatedBy,Guid UpdatedBy,DateTimeOffset UpdatedAt,IReadOnlyList<CartLine> Lines);
public sealed record KitchenStationLine(Guid SaleId,string OrderState,long OrderVersion,string Station,Guid VariantId,string Description,int Quantity);

public sealed partial class SalesTransactions
{
    private static void ChannelsAndDraftsEnabled()
    {
#if !(CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        throw new InvalidOperationException("Channel policies, order drafts and station routing require development/qualification profile");
#endif
    }
    private const string CurrentChannelPolicy="NOT EXISTS(SELECT 1 FROM sales_channel_policy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)";
    private static string NormalizeStation(string station)
    {
        if(string.IsNullOrWhiteSpace(station))throw new ArgumentException("Kitchen station required");
        var v=station.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        if(!Regex.IsMatch(v,"\\A[A-Z0-9._-]{1,64}\\z",RegexOptions.CultureInvariant))
            throw new ArgumentException("Kitchen station requires 1-64 ASCII letters, digits or . _ -");
        return v;
    }
    private static async Task<ChannelPolicyRow?> CurrentPolicy(Sql s,Guid variant)=>
        (await s.Read("SELECT p.variant_id,p.revision_id,p.counter_enabled,p.dine_in_enabled,p.takeout_enabled,p.delivery_enabled,p.kitchen_station FROM sales_channel_policy p WHERE p.branch_id=@b AND p.variant_id=@id AND "+CurrentChannelPolicy,
            r=>new ChannelPolicyRow(r.GetGuid(0),r.GetGuid(1),r.GetBoolean(2),r.GetBoolean(3),r.GetBoolean(4),r.GetBoolean(5),r.GetString(6)),("id",Id(variant)))).SingleOrDefault();

    private static async Task<string?> FreezeKitchenStation(Sql s,Guid variant)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        return (await CurrentPolicy(s,variant))?.KitchenStation;
#else
        await Task.CompletedTask;return null;
#endif
    }
    private static async Task RequireDeliveryChannelEnabled(Sql s,Guid variant)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var policy=await CurrentPolicy(s,variant);
        Must(policy is null||policy.DeliveryEnabled,"Menu variant is disabled for delivery channel");
#else
        await Task.CompletedTask;
#endif
    }

    public Task<MutationOutcome> PublishChannelPolicyAsync(BranchScope scope,SalesRequest r,PublishChannelPolicy c,CancellationToken ct=default)
    {
        ChannelsAndDraftsEnabled();if(scope.Feature!="erp"||scope.Action!="catalog_write")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("channel-policy",r.Key,Id(r.SourceId),Id(c.VariantId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId&&c.SourceId==Id(c.RevisionId),"Source-bound channel policy revision required");
            var station=NormalizeStation(c.KitchenStation);var s=new Sql(w,t);
            await s.One("SELECT variant_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id FOR SHARE",x=>x.GetGuid(0),("id",c.VariantId));
            var prior=await CurrentPolicy(s,c.VariantId);Must(prior?.RevisionId==c.ExpectedRevisionId,"Channel policy revision changed");
            await s.Change("INSERT INTO sales_channel_policy(branch_id,revision_id,variant_id,prior_revision_id,counter_enabled,dine_in_enabled,takeout_enabled,delivery_enabled,kitchen_station,source_id,actor) VALUES(@b,@rev,@variant,@prior,@counter,@dineIn,@takeout,@delivery,@station,@source,@actor)",
                ("rev",c.RevisionId),("variant",c.VariantId),("prior",c.ExpectedRevisionId),("counter",c.CounterEnabled),("dineIn",c.DineInEnabled),("takeout",c.TakeoutEnabled),("delivery",c.DeliveryEnabled),("station",station),("source",c.SourceId),("actor",s.Actor));
            w.AppendAudit("sales.channel-policy",c.VariantId.ToString("D"),"Immutable channel availability and kitchen station revision",r.SourceId.ToString("D"));
            await w.AppendEventAsync("sales.channel-policy",JsonSerializer.Serialize(new{c.VariantId,c.RevisionId,kitchenStation=station},Json),t);
            return JsonSerializer.Serialize(new{c.VariantId,c.RevisionId,kitchenStation=station},Json);
        },ct);
    }

    public Task<List<ChannelPolicyRow>> ChannelPoliciesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        ChannelsAndDraftsEnabled();
        var ok=(w.Scope.Feature=="sales"&&w.Scope.Action=="menu.read")||(w.Scope.Feature=="erp"&&w.Scope.Action=="catalog_read");
        if(!ok)throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        return new Sql(w,ct).Read("SELECT p.variant_id,p.revision_id,p.counter_enabled,p.dine_in_enabled,p.takeout_enabled,p.delivery_enabled,p.kitchen_station FROM sales_channel_policy p WHERE p.branch_id=@b AND "+CurrentChannelPolicy+" ORDER BY p.variant_id LIMIT @limit OFFSET @offset",
            r=>new ChannelPolicyRow(r.GetGuid(0),r.GetGuid(1),r.GetBoolean(2),r.GetBoolean(3),r.GetBoolean(4),r.GetBoolean(5),r.GetString(6)),("limit",limit),("offset",offset));
    }

    public Task<MutationOutcome> ParkOrderDraftAsync(BranchScope scope,SalesRequest r,ParkOrderDraft c,CancellationToken ct=default)
    {
        ChannelsAndDraftsEnabled();if(scope.Feature!="sales"||scope.Action!="confirm-cart")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("order-draft-park",r.Key,Id(r.SourceId),Id(c.DraftId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact draft source required");
            if(c.Channel is not ("Counter" or "DineIn" or "Takeout"))throw new ArgumentException("Valid order channel required");
            var table=string.IsNullOrWhiteSpace(c.TableLabel)?null:Bounded(c.TableLabel,40);
            var notes=string.IsNullOrWhiteSpace(c.Notes)?null:Bounded(c.Notes,300);
            if(c.Lines is null||c.Lines.Count is <1 or >100||c.Lines.Any(x=>x is null||x.Quantity is <1 or >10000))throw new ArgumentException("Draft requires 1-100 valid lines");
            var s=new Sql(w,t);
            foreach(var line in c.Lines)
            {
                Id(line.VariantId);Id(line.Revision);
                await s.One("SELECT variant_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id AND revision_id=@rev AND enabled FOR SHARE",x=>x.GetGuid(0),("id",line.VariantId),("rev",line.Revision));
                var policy=await CurrentPolicy(s,line.VariantId);
                if(policy is not null)
                {
                    var allowed=c.Channel switch{"Counter"=>policy.CounterEnabled,"DineIn"=>policy.DineInEnabled,"Takeout"=>policy.TakeoutEnabled,_=>false};
                    Must(allowed,"Menu variant disabled for selected channel");
                }
            }
            var linesJson=JsonSerializer.Serialize(c.Lines,Json);
            long nextVersion;
            if(c.ExpectedVersion is null)
            {
                await s.Change("INSERT INTO sales_order_draft(branch_id,draft_id,channel,table_label,notes,lines_json,state,version,created_by,updated_by) VALUES(@b,@id,@channel,CAST(@table AS text),CAST(@notes AS text),CAST(@lines AS jsonb),'Parked',0,@actor,@actor)",
                    ("id",c.DraftId),("channel",c.Channel),("table",table),("notes",notes),("lines",linesJson),("actor",s.Actor));
                nextVersion=0;
            }
            else
            {
                await s.Change("UPDATE sales_order_draft SET channel=@channel,table_label=CAST(@table AS text),notes=CAST(@notes AS text),lines_json=CAST(@lines AS jsonb),version=version+1,updated_by=@actor,updated_at=clock_timestamp() WHERE branch_id=@b AND draft_id=@id AND state='Parked' AND version=@v",
                    ("id",c.DraftId),("channel",c.Channel),("table",table),("notes",notes),("lines",linesJson),("actor",s.Actor),("v",c.ExpectedVersion.Value));
                nextVersion=checked(c.ExpectedVersion.Value+1);
            }
            w.AppendAudit("sales.order-draft-park",c.DraftId.ToString("D"),"Parked order draft (no stock reservation or financial effect)",r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new{c.DraftId,c.Channel,state="Parked",version=nextVersion},Json);
        },ct);
    }

    public Task<MutationOutcome> CloseOrderDraftAsync(BranchScope scope,SalesRequest r,CloseOrderDraft c,CancellationToken ct=default)
    {
        ChannelsAndDraftsEnabled();if(scope.Feature!="sales"||scope.Action!="confirm-cart")throw new UnauthorizedAccessException();
        return tx.ExecuteMutationAsync(scope,new("order-draft-close",r.Key,Id(r.SourceId),Id(c.DraftId).ToString("D"),Digest(c)),async(w,t)=>{
            Must(c.SourceId==r.SourceId,"Exact draft close source required");
            if(c.NextState is not ("Resumed" or "Cancelled"))throw new ArgumentException("Resumed or Cancelled required");
            var s=new Sql(w,t);
            await s.Change("UPDATE sales_order_draft SET state=@state,version=version+1,updated_by=@actor,updated_at=clock_timestamp() WHERE branch_id=@b AND draft_id=@id AND state='Parked' AND version=@v",
                ("state",c.NextState),("actor",s.Actor),("id",c.DraftId),("v",c.ExpectedVersion));
            w.AppendAudit("sales.order-draft-close",c.DraftId.ToString("D"),"Order draft transitioned to "+c.NextState,r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(new{c.DraftId,state=c.NextState,version=checked(c.ExpectedVersion+1)},Json);
        },ct);
    }

    public Task<List<OrderDraftRow>> OrderDraftsAsync(PlatformWork w,string? state,int limit,int offset,CancellationToken ct)
    {
        ChannelsAndDraftsEnabled();if(w.Scope.Feature!="sales"||w.Scope.Action!="menu.read")throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        if(state is not null&&state is not ("Parked" or "Resumed" or "Cancelled"))throw new ArgumentException("Valid draft state required");
        return new Sql(w,ct).Read("SELECT draft_id,channel,table_label,notes,state,version,created_by,updated_by,updated_at,lines_json::text FROM sales_order_draft WHERE branch_id=@b AND (CAST(@state AS text) IS NULL OR state=CAST(@state AS text)) ORDER BY updated_at DESC,draft_id LIMIT @limit OFFSET @offset",
            r=>new OrderDraftRow(r.GetGuid(0),r.GetString(1),r.IsDBNull(2)?null:r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.GetString(4),r.GetInt64(5),r.GetGuid(6),r.GetGuid(7),new DateTimeOffset(r.GetDateTime(8),TimeSpan.Zero),
                JsonSerializer.Deserialize<List<CartLine>>(r.GetString(9),Json)??new()),("state",state),("limit",limit),("offset",offset));
    }

    public async Task<List<KitchenStationLine>> KitchenStationQueueAsync(PlatformWork w,string? station,int limit,int offset,CancellationToken ct)
    {
        ChannelsAndDraftsEnabled();
        var ok=w.Scope.Feature=="sales"&&w.Scope.Action is "kitchen.read" or "report.read";
        if(!ok)throw new UnauthorizedAccessException();
        if(limit is <1 or >100||offset<0)throw new ArgumentException("Valid page required");
        var filter=string.IsNullOrWhiteSpace(station)?null:NormalizeStation(station);
        var orders=await new Sql(w,ct).Read("""
            SELECT o.sale_id,o.state,o.version,o.bill_snapshot::text
            FROM sales_order o
            JOIN sales_shift sh ON sh.branch_id=o.branch_id AND sh.shift_id=o.shift_id
            JOIN sales_register reg ON reg.branch_id=sh.branch_id AND reg.drawer_id=sh.drawer_id
            WHERE o.branch_id=@b AND o.state IN ('Confirmed','Preparing','Ready')
              AND NOT (reg.operating_mode='PopUp' AND reg.fulfillment_style='DirectCounter')
            ORDER BY o.confirmed_at ASC,o.sale_id ASC LIMIT @limit OFFSET @offset
            """,
            r=>(Id:r.GetGuid(0),State:r.GetString(1),Version:r.GetInt64(2),Bill:r.GetString(3)),("limit",limit),("offset",offset));
        var result=new List<KitchenStationLine>();
        foreach(var o in orders)
        {
            using var doc=JsonDocument.Parse(o.Bill);
            if(doc.RootElement.TryGetProperty("lines",out var arr)&&arr.ValueKind==JsonValueKind.Array)
            {
                foreach(var el in arr.EnumerateArray())
                {
                    var st=el.TryGetProperty("kitchenStation",out var ks)&&ks.ValueKind==JsonValueKind.String?ks.GetString()!:"UNASSIGNED";
                    if(filter is not null&&st!=filter)continue;
                    result.Add(new(o.Id,o.State,o.Version,st,el.GetProperty("variantId").GetGuid(),el.GetProperty("description").GetString()??"",el.GetProperty("quantity").GetInt32()));
                }
            }
            else if(filter is null||filter=="UNASSIGNED")
            {
                result.Add(new(o.Id,o.State,o.Version,"UNASSIGNED",doc.RootElement.GetProperty("variant").GetGuid(),doc.RootElement.GetProperty("description").GetString()??"",doc.RootElement.GetProperty("quantity").GetInt32()));
            }
        }
        return result;
    }
}
