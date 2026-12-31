using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private sealed record StockPlan(Balance Old,StockBalance Next,long Cost,Mapping Map,StockKey? Destination,Balance? DestinationOld,StockBalance? DestinationNext,Guid? OriginalMovement);
    private static StockOperation NormalizeStock(StockOperation c)
    {
        ArgumentNullException.ThrowIfNull(c);Required(c.SourceId);Required(c.RequestId);Required(c.ApprovalId);Key(c.Key);Version(c.ExpectedVersion);
        if(c.Kind is not ("count" or "waste" or "transfer" or "supplier_return"))throw new ArgumentException("Unsupported stock operation");
        if(!StockRules.Representable(c.Quantity)||(c.Kind!="count"&&c.Quantity<=0))throw new ArgumentException("Invalid quantity");
        if(c.Kind=="transfer")
        {
            if(c.DestinationLocationId is not Guid destination||destination==Guid.Empty||destination==c.Key.LocationId||c.ExpectedDestinationVersion is not long v)throw new ArgumentException("Distinct destination and version required");
            Version(v);
        }
        else if(c.DestinationLocationId!=null||c.ExpectedDestinationVersion!=null)throw new ArgumentException("Unexpected destination");
        if((c.Kind=="supplier_return")!=c.ReceiptId.HasValue||c.ReceiptId==Guid.Empty)throw new ArgumentException("Original receipt required for supplier return only");
        return c with{Quantity=decimal.Parse(c.Quantity.ToString("G29",System.Globalization.CultureInfo.InvariantCulture),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture),Reason=FinanceReason(c.Reason)};
    }

    private static Consumption RemoveAvailable(Balance b,decimal qty)
    {
        if(qty>b.Stock.OnHand-b.Stock.Reserved-b.Allocated)throw new InvalidOperationException("Reserved or allocated stock cannot be removed");
        var removed=StockRules.ConsumeReserved(StockRules.Reserve(b.Stock,qty),qty);
        return removed;
    }

    private static async Task<StockPlan> PlanStock(Sql s,StockOperation c)
    {
        await ActiveKey(s,c.Key);
        await EnsureNotFrozenByCycleCount(s,c.Key,c.Kind);
        var b=await Load(s,c.Key);Expect(b,c.ExpectedVersion);
        var inv=await Mapped(s,"inventory_receipt");
        var qty=c.Kind=="count"?b.Stock.OnHand-c.Quantity:c.Quantity;
        if(qty<0)throw new InvalidOperationException("Positive count variance requires explicit approved valuation policy");
        if(c.Kind=="supplier_return")
        {
            var rr=await s.One("""
                SELECT rr.quantity,rr.cost_centavos,rr.movement_id,rr.source_id,m.journal_id
                FROM erp_receiving_report rr JOIN erp_stock_movement m ON m.branch_id=rr.branch_id AND m.movement_id=rr.movement_id
                WHERE rr.branch_id=@branch AND rr.receipt_id=@receipt AND m.location_id=@location AND m.item_id=@item
                  AND m.effect_kind='receive' AND m.subject_id=rr.receipt_id AND m.event_source=rr.source_id
                  AND m.quantity_delta=rr.quantity AND m.value_delta_centavos=rr.cost_centavos
                """,r=>(Qty:r.GetDecimal(0),Cost:r.GetInt64(1),Movement:r.GetGuid(2),Source:r.GetGuid(3),Journal:NullableGuid(r,4)),("receipt",c.ReceiptId),("location",c.Key.LocationId),("item",c.Key.ItemId));
            if(qty!=rr.Qty)throw new InvalidOperationException("Only full original receiving report return enabled");
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_supplier_return WHERE branch_id=@branch AND receipt_id=@receipt) OR EXISTS(SELECT 1 FROM erp_supplier_invoice WHERE branch_id=@branch AND receipt_id=@receipt)",r=>r.GetBoolean(0),("receipt",c.ReceiptId)))
                throw new InvalidOperationException("Receipt already returned or invoiced; AP credit-note policy required");
#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_three_way_match WHERE branch_id=@branch AND receipt_id=@receipt)",r=>r.GetBoolean(0),("receipt",c.ReceiptId)))throw new InvalidOperationException("Receipt already matched; AP credit-note policy required");
#endif
            if(qty>b.Stock.OnHand-b.Stock.Reserved-b.Allocated||rr.Cost>b.Stock.ValueCentavos)throw new InvalidOperationException("Historical return exceeds available stock or value");
            var next=b.Stock with{OnHand=b.Stock.OnHand-qty,ValueCentavos=checked(b.Stock.ValueCentavos-rr.Cost)};
            if(next.OnHand==0&&next.ValueCentavos!=0)throw new InvalidOperationException("Historical return leaves unmatched residual value");
            var map=rr.Cost==0?new Mapping(inv.Credit,inv.Debit):
                await OriginalPair(s,rr.Journal??throw new InvalidOperationException("Missing receipt journal"),rr.Source,c.ReceiptId!.Value,"inventory_receipt",rr.Cost);
            if(rr.Cost>0)map=new(map.Credit,map.Debit);
            return new(b,next,rr.Cost,map,null,null,null,rr.Movement);
        }
        if(c.Kind=="transfer")
        {
            var destination=new StockKey(c.DestinationLocationId!.Value,c.Key.ItemId);
            await ActiveKey(s,destination);
            var target=await Load(s,destination);Expect(target,c.ExpectedDestinationVersion!.Value);
            var removed=RemoveAvailable(b,qty);
            var next=StockRules.Receive(target.Stock,qty,removed.CostCentavos);
            // A single branch-wide inventory account: explicit balanced intra-account movement.
            return new(b,removed.Balance,removed.CostCentavos,new(inv.Debit,inv.Debit),destination,target,next,null);
        }
        var loss=await Mapped(s,c.Kind=="count"?"stock_count_loss":"stock_waste");
        if(loss.Credit!=inv.Debit||loss.Debit==loss.Credit)throw new InvalidOperationException("Loss must clear approved inventory control account");
        if(qty==0)return new(b,b.Stock,0,loss,null,null,null,null);
        var reduction=RemoveAvailable(b,qty);
        return new(b,reduction.Balance,reduction.CostCentavos,loss,null,null,null,null);
    }
    private static async Task CheckStockPosting(Sql s,StockOperation c,Mapping map)
    {
        await s.One("SELECT period_id FROM erp_period WHERE branch_id=@branch AND @day BETWEEN start_date AND end_date AND NOT locked FOR UPDATE",r=>r.GetGuid(0),("day",c.BusinessDate));
        foreach(var account in new[]{map.Debit,map.Credit}.Distinct().OrderBy(x=>x))
            await s.One("SELECT account_id FROM erp_account WHERE branch_id=@branch AND account_id=@id AND active",r=>r.GetGuid(0),("id",account));
    }

    public Task<ErpResult> RequestStockOperationAsync(PlatformWork w,RequestStockOperation c,CancellationToken ct)
    {
        Scope(w,"stock_manage");c=c with{Command=NormalizeStock(c.Command)};
        if(c.SourceId==c.Command.SourceId||c.SourceId==c.Command.ApprovalId)throw new ArgumentException("Separate request source required");
        return Execute(w,"proc_stock_request",c.SourceId,c,async s=>{
            var plan=await PlanStock(s,c.Command);
            await CheckStockPosting(s,c.Command,plan.Map);
            var digest=ApprovalDigest(s.Branch,s.Actor,"stock_request",c.Command);
            await s.Changed("INSERT INTO erp_stock_command(branch_id,request_id,requester_id,source_id,approval_id,kind,command_json,digest,created_at) VALUES(@branch,@id,@actor,@source,@approval,@kind,@command,@digest,now())",
                ("id",c.Command.RequestId),("actor",s.Actor),("source",c.SourceId),("approval",c.Command.ApprovalId),("kind",c.Command.Kind),("command",JsonSerializer.Serialize(c.Command,Json)),("digest",digest));
            return Document();
        },ct);
    }
    private static async Task RequireStockRequest(Sql s,Guid requester,StockOperation c)
    {
        var digest=ApprovalDigest(s.Branch,requester,"stock_request",c);
        var rows=await s.Read("SELECT request_id FROM erp_stock_command WHERE branch_id=@branch AND request_id=@id AND approval_id=@approval AND requester_id=@requester AND digest=@digest",
            r=>r.GetGuid(0),("id",c.RequestId),("approval",c.ApprovalId),("requester",requester),("digest",digest));
        if(rows.Count!=1)throw new UnauthorizedAccessException("Exact stock request required");
    }
    private static string StockApprovalAction(StockOperation c)=>c.Kind=="supplier_return"?"supplier_return":"stock_operation";
    public Task<ErpResult> ApproveStockOperationAsync(PlatformWork w,ApproveStockOperation c,CancellationToken ct)
    {
        Scope(w,"approve_finance");Required(c.RequesterId);c=c with{Command=NormalizeStock(c.Command)};
        return Execute(w,"proc_stock_approve",c.SourceId,c,async s=>{
            await RequireStockRequest(s,c.RequesterId,c.Command);
            var p=await PlanStock(s,c.Command);await CheckStockPosting(s,c.Command,p.Map);
            await RequireStockDiscrepancyInvestigationIfSignificant(s,c.Command.RequestId,c.Command.Kind,Math.Abs(p.Old.Stock.OnHand-p.Next.OnHand),p.Cost,c.RequesterId);
            await IssueFinanceApproval(s,w,c.Command.ApprovalId,c.RequesterId,StockApprovalAction(c.Command),new{Command=c.Command,p.Cost,p.Map});
            return Document();
        },ct);
    }
    public Task<ErpResult> PostStockOperationAsync(PlatformWork w,StockOperation c,CancellationToken ct)
    {
        Scope(w,"stock_manage");c=NormalizeStock(c);
        return Execute(w,"proc_stock_post",c.SourceId,c,async s=>{
            await RequireStockRequest(s,s.Actor,c);
            var p=await PlanStock(s,c);await CheckStockPosting(s,c,p.Map);
            var approval=await ConsumeFinanceApproval(s,c.ApprovalId,StockApprovalAction(c),new{Command=c,p.Cost,p.Map});
            await RequireUnusedApproval(s,c.ApprovalId);
            Guid? journal=null;
            var kind=c.Kind switch{"count"=>"stock_count_loss","waste"=>"stock_waste","transfer"=>"stock_transfer","supplier_return"=>"supplier_return",_=>throw new InvalidOperationException()};
            if(p.Cost>0)
            {
                var lines=c.Kind=="transfer"?new[]{new JournalLine(p.Map.Debit,p.Cost,0),new JournalLine(p.Map.Credit,0,p.Cost)}:Pair(p.Map,p.Cost);
                journal=await Journal(s,c.SourceId,c.RequestId,kind,c.BusinessDate,lines,null,c.ApprovalId,approval.Manager,c.Reason);
            }
            var effects=new List<StockEffect>();
            if(p.Next!=p.Old.Stock)
            {
                var effect=await Move(s,c.Key,p.Old,p.Next,c.SourceId,c.Kind=="transfer"?"transfer_out":c.Kind,c.RequestId,p.OriginalMovement,journal,c.ApprovalId,approval.Manager,c.Reason);
                effects.Add(effect);
                if(p.Destination is StockKey destination)
                    effects.Add(await Move(s,destination,p.DestinationOld!,p.DestinationNext!,c.SourceId,"transfer_in",c.RequestId,null,journal,null,null,c.Reason));
                if(c.Kind=="supplier_return")
                    await s.Changed("INSERT INTO erp_supplier_return(branch_id,return_id,receipt_id,source_id,quantity,cost_centavos,movement_id,journal_id,approval_id,actor,business_date,created_at) VALUES(@branch,@id,@receipt,@source,@qty,@cost,@movement,@journal,@approval,@actor,@day,now())",
                        ("id",c.RequestId),("receipt",c.ReceiptId),("source",c.SourceId),("qty",c.Quantity),("cost",p.Cost),("movement",effect.MovementId),("journal",journal),("approval",c.ApprovalId),("actor",s.Actor),("day",c.BusinessDate));
            }
            await s.Changed("INSERT INTO erp_stock_command_result(branch_id,request_id,source_id,journal_id,created_at) VALUES(@branch,@id,@source,@journal,now())",("id",c.RequestId),("source",c.SourceId),("journal",journal));
            return new(effects,journal,p.Cost);
        },ct);
    }

    public Task<List<StockOperationRow>> StockOperationsAsync(PlatformWork w,int limit,int offset,bool manager,CancellationToken ct)
    {
        Scope(w,manager?"approve_finance":"stock_manage");var s=new Sql(w,ct);
        var args=Page(limit,offset).Concat(new (string,object?)[]{("actor",s.Actor),("manager",manager)}).ToArray();
        return s.Read("""
            SELECT q.requester_id,q.command_json,
                CASE WHEN x.request_id IS NOT NULL THEN 'posted' WHEN a.approval_id IS NULL THEN 'pending'
                  WHEN a.consumed_at IS NOT NULL THEN 'consumed' WHEN a.expires_at<=now() THEN 'expired'
                  WHEN ses."Id" IS NULL OR ses."Revoked" OR ses."ExpiresAt"<=now() THEN 'approval_stale'
                  ELSE 'approved' END,
                q.created_at,a.expires_at
            FROM erp_stock_command q LEFT JOIN erp_finance_approval a USING(branch_id,approval_id)
            LEFT JOIN sessions ses ON ses."Id"=a.approved_session_id
            LEFT JOIN erp_stock_command_result x USING(branch_id,request_id)
            WHERE q.branch_id=@branch AND ((@manager AND q.requester_id<>@actor) OR (NOT @manager AND q.requester_id=@actor))
            ORDER BY q.created_at DESC,q.request_id LIMIT @limit OFFSET @offset
            """,r=>new StockOperationRow(r.GetGuid(0),JsonSerializer.Deserialize<StockOperation>(r.GetString(1),Json)??throw new InvalidOperationException("Stored stock command invalid"),r.GetString(2),new DateTimeOffset(r.GetDateTime(3),TimeSpan.Zero),r.IsDBNull(4)?null:new DateTimeOffset(r.GetDateTime(4),TimeSpan.Zero)),args);
    }
}
