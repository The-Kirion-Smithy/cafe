using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales.Domain;
using Cafe.Api.Platform;
using Forge.OperationalLifecycle;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cafe.Api.Modules.Sales;

// Server-only commands. A future route must derive terminal identity from a qualified device binding.
// No public routes are registered by this checkpoint.
public sealed record SalesRequest(Guid SourceId,string Key);
public sealed record OpenDrawer(Guid ShiftId,Guid DrawerId,Guid TerminalId,long OpeningCentavos,OpeningFunding? Funding=null);
public sealed record Custody(Guid ShiftId,Guid TerminalId,long Epoch,long Version);
public sealed record ConfirmOrder(Custody Custody,Guid SaleId,Guid VariantId,Guid Revision,int Quantity);
public sealed record CartLine(Guid VariantId,Guid Revision,int Quantity)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Guid? ModifierRevisionId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ModifierSelection>? Modifiers {get;init;}
}
public sealed record ConfirmCart(Custody Custody,Guid SaleId,IReadOnlyList<CartLine> Lines);
public sealed record SubmitEvidence(Custody Custody,Guid SaleId,long SaleVersion,Guid TenderId,string Channel,string EvidenceReference,long AmountCentavos);
public sealed record ConfirmElectronic(Custody Custody,Guid SaleId,long SaleVersion,Guid TenderId,string Channel,string EvidenceReference,long AmountCentavos,bool VerifiedMerchantEvidence);
public sealed record ResolveEvidence(Guid SaleId,long SaleVersion,Guid TenderId,bool Confirm,string Reason);
public sealed record TenderView(Guid SaleId,long Version,Guid TenderId,string State,long PaidCentavos,long RemainingCentavos,bool FullyPaid);
public sealed record ApproveDrawerOperation(Guid ShiftId,long ShiftVersion,Guid OperationId,string Kind,long AmountCentavos,Guid ApprovalId,string Reason);
public sealed record BeginDrawerOperation(Custody Custody,Guid OperationId,string Kind,long AmountCentavos,Guid ApprovalId,string Reason);
public sealed record FinishDrawerOperation(Custody Custody,Guid OperationId);
public sealed record CancelDrawerOperation(Guid ShiftId,long ShiftVersion,Guid OperationId,string Reason);
public sealed record DrawerOperationView(Guid OperationId,long ShiftVersion,string Kind,long AmountCentavos,string State,Guid? JournalId=null);
public sealed record MixedRefund(Custody Custody,ReverseMixedTenders Reversal);
public sealed record MixedRefundView(Guid SaleId,long SaleVersion,long ShiftVersion,Guid ApprovalId,string State,long CashCentavos,long ClearingCentavos,IReadOnlyList<Guid>? JournalIds=null);
public sealed record ReviewPhysicalRecovery(Guid ShiftId,long ShiftVersion,Guid IntentId,string Kind,string Observation,long? ObservedCashCentavos,string EvidenceReference,string Reason);
public sealed record PhysicalRecoveryView(Guid IntentId,string State,string Observation);
public sealed record CashIntent(Custody Custody,Guid SaleId,long SaleVersion,Guid ExchangeId,long ReceivedCentavos);
public sealed record CompleteCash(Custody Custody,Guid SaleId,long SaleVersion,Guid ExchangeId);
public sealed record KitchenStep(Guid SaleId,long Version);
public sealed record KitchenDelivery(Guid SaleId,long Version,Guid OutboxId);
public sealed record KitchenView(Guid SaleId,long Version,string State);
public sealed record CountReviewView(Guid ShiftId,long CountVersion,long ExpectedCentavos,long ActualCentavos,long VarianceCentavos);
public sealed record BlindCount(Custody Custody,long ActualCentavos,bool RequireInitiated=false);
public sealed record ApproveClose(Guid ShiftId,long CountVersion,Guid ApprovalId,string Reason);
public sealed record CloseDrawer(Custody Custody,Guid? ApprovalId,string Reason,IReadOnlyList<Guid>? DailyExpenseHandovers=null);
public sealed record ApproveVoid(Guid SaleId,long SaleVersion,Guid ExchangeId,Guid ApprovalId,string Reason);
public sealed record UnpaidVoid(Custody Custody,Guid SaleId,long SaleVersion,Guid ApprovalId,string Reason);
public sealed record ApproveExchangeCancel(Guid ShiftId,Guid SaleId,Guid ExchangeId,Guid ApprovalId,string Reason,string Certification,string EvidenceReference);
public sealed record CancelExchange(Custody Custody,Guid SaleId,Guid ExchangeId,Guid ApprovalId,string Reason,string Certification,string EvidenceReference);
public sealed record VoidCash(Custody Custody,Guid SaleId,long SaleVersion,Guid ExchangeId,Guid ApprovalId,string Reason);
public sealed record ShiftView(Guid ShiftId,long Epoch,long Version,string State);
public sealed record SaleView(Guid SaleId,long Version,string State,long TotalCentavos,Guid? JournalId=null,long? CostCentavos=null);
public sealed record ExchangeView(Guid ExchangeId,long ShiftVersion,long ReceivedCentavos,long ChangeCentavos,long AppliedCentavos);
public sealed record ApprovalView(Guid ApprovalId,string Action);

public sealed partial class SalesTransactions(IPlatformTransactions tx,IErpTransactions erp,IBranchAccess access,IErpFinance finance,IErpHistoricalDrawerFinance? historical=null)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private sealed record Shift(Guid Id,Guid Drawer,Guid Terminal,Guid Cashier,DateOnly Day,long Version,long Epoch,string State,long Opening);
    private sealed record Component(Guid LocationId,Guid ItemId,decimal Quantity);
    private sealed record BillLine(Guid VariantId,Guid Revision,string Description,int Quantity,long UnitCentavos,long TotalCentavos,Guid? RecipeVersionId,IReadOnlyList<Component> Components)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Guid? ModifierRevisionId {get;init;}
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<FrozenModifier>? Modifiers {get;init;}
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public MenuLabel? MenuLabel {get;init;}
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? KitchenStation {get;init;}
    }
    private sealed record Bill(Guid Variant,Guid Revision,string Description,int Quantity,long Unit,long Total,Guid Location,Guid Item,decimal Demand,IReadOnlyList<BillLine>? Lines=null,DeliveryFee? Delivery=null);
    private sealed record Order(Guid Id,Guid Shift,string State,long Version,Bill Bill);
    private sealed record Catalog(Guid Revision,string Description,long Unit,Guid Location,Guid Item,decimal PerItem,Guid? RecipeVersion);
    private sealed record Ingredient(Guid ItemId,decimal Quantity);
    private sealed record Recipe(decimal Increment,decimal Yield,IReadOnlyList<Ingredient> Ingredients);
    private sealed record Electronic(Guid Id,long Amount,string State);
    private sealed record DrawerOperation(Guid Id,Guid Shift,long Epoch,Guid Actor,Guid Terminal,string Kind,long Amount,string Reason,Guid Approval,string State);
    private sealed record MixedIntent(Guid Shift,Guid Sale,long Epoch,Guid Actor,Guid Terminal,string Command,string State);
    private sealed record Exchange(Guid Id,Guid Shift,Guid Sale,long Epoch,Guid Actor,Guid Terminal,string Kind,long Received,long Change,long Applied,string State);
    private sealed record Tender(Guid Id,long Amount,Guid Journal);
    private sealed record Count(long Version,long Actual,long Expected);
    private sealed record Approval(Guid Manager,Guid Session,string Digest,Guid Requester,bool Valid);
    private static void Must(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    private static Guid Id(Guid id)=>id==Guid.Empty?throw new ArgumentException("Missing identity"):id;
    private static string Reason(string reason)=>string.IsNullOrWhiteSpace(reason)||reason.Length>500?throw new ArgumentException("Reason required"):reason.Trim();
    private static string Digest<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,Json)));

    private sealed class Sql(PlatformWork w,CancellationToken ct)
    {
        public Guid Branch=>w.Scope.BranchId;
        public Guid Actor=>w.Scope.ActorId;
        public Guid Session=>w.Scope.SessionId;
        public CancellationToken Token=>ct;
        private DbCommand Command(string sql,(string,object?)[] args)
        {
            var current=w.Db.Database.CurrentTransaction??throw new InvalidOperationException("Caller transaction required");
            var c=w.Db.Database.GetDbConnection().CreateCommand();c.Transaction=current.GetDbTransaction();c.CommandText=sql;
            foreach(var (key,value) in args.Prepend(("b",(object?)Branch)))
            {
                var p=c.CreateParameter();p.ParameterName=key;
                if(value is null){p.DbType=DbType.Guid;p.Value=DBNull.Value;}
                else if(value is DateOnly day){p.DbType=DbType.Date;p.Value=day.ToDateTime(TimeOnly.MinValue);}
                else p.Value=value;
                c.Parameters.Add(p);
            }
            return c;
        }
        public async Task<T> One<T>(string sql,Func<DbDataReader,T> map,params (string,object?)[] args)
        {
            await using var c=Command(sql,args);await using var r=await c.ExecuteReaderAsync(ct);
            Must(await r.ReadAsync(ct),"Missing scoped resource");var row=map(r);Must(!await r.ReadAsync(ct),"Ambiguous scoped resource");return row;
        }
        public async Task Change(string sql,params (string,object?)[] args)
        {
            await using var c=Command(sql,args);Must(await c.ExecuteNonQueryAsync(ct)==1,"Sales state/version conflict");
        }
        public async Task<List<T>> Read<T>(string sql,Func<DbDataReader,T> map,params (string,object?)[] args)
        {
            await using var c=Command(sql,args);await using var r=await c.ExecuteReaderAsync(ct);
            var rows=new List<T>();while(await r.ReadAsync(ct))rows.Add(map(r));return rows;
        }
    }
    private Task<MutationOutcome> Run<T>(BranchScope scope,SalesRequest r,string action,Guid resource,T command,Func<PlatformWork,Sql,CancellationToken,Task<object>> effect,CancellationToken ct)
    {
        if(scope.Feature!="sales"||scope.Action!=action)throw new UnauthorizedAccessException();
        Id(scope.ActorId);Id(scope.BranchId);Id(scope.SessionId);Id(resource);Id(r.SourceId);
        var identity=new MutationIdentity(action,r.Key,r.SourceId,resource.ToString("D"),Digest(command));
        if(action is "delivery-custody-review" or "delivery-custody-approve" or "delivery-custody-resolve" or "drawer-recovery-review" or "drawer-operation-intent" or "drawer-recovery-approve" or "drawer-recovery-resolve")
            identity=identity with{RecoveryCommandJson=JsonSerializer.Serialize(command,Json)};
        return tx.ExecuteMutationAsync(scope,identity,async(w,t)=>{
            object result;
            try { result=await effect(w,new Sql(w,t),t); }
            catch(OverflowException) { throw new ArgumentException("Quantity or monetary limit exceeded"); }
            w.AppendAudit("sales."+action,resource.ToString("D"),"Authoritative transition",r.SourceId.ToString("D"));
            return JsonSerializer.Serialize(result,Json);
        },ct);
    }
    private static Task<Shift> ShiftBy(Sql s,Guid id)=>s.One("SELECT shift_id,drawer_id,terminal_id,cashier_id,business_date,version,custody_epoch,state,opening_centavos FROM sales_shift WHERE branch_id=@b AND shift_id=@id FOR UPDATE",
        x=>new Shift(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetGuid(3),x.GetFieldValue<DateOnly>(4),x.GetInt64(5),x.GetInt64(6),x.GetString(7),x.GetInt64(8)),("id",id));
    private static async Task<Shift> Own(Sql s,Custody c,string state="Open")
    {
        var sh=await ShiftBy(s,c.ShiftId);
        Must(sh.Cashier==s.Actor&&sh.Terminal==c.TerminalId&&sh.Epoch==c.Epoch,"Original custody/epoch required");
        if(state=="Open"&&sh.State!="Open")
            CafePosShiftLifecycleAdapter.RequireOperationalCommand(sh.State,PosOperationalCommand.CreateOrder);
        Must(sh.Version==c.Version&&sh.State==state,"Original custody/version/epoch required");
        Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND terminal_id=@terminal AND enabled)",x=>x.GetBoolean(0),("drawer",sh.Drawer),("terminal",sh.Terminal)),"Register unavailable");
        return sh;
    }
    private static Task<Order> OrderBy(Sql s,Guid id)=>s.One("SELECT sale_id,shift_id,state,version,bill_snapshot::text FROM sales_order WHERE branch_id=@b AND sale_id=@id FOR UPDATE",
        x=>new Order(x.GetGuid(0),x.GetGuid(1),x.GetString(2),x.GetInt64(3),JsonSerializer.Deserialize<Bill>(x.GetString(4),Json)??throw new InvalidOperationException("Invalid bill")),("id",id));
    private static void At(Order o,Shift sh,long version)=>Must(o.Shift==sh.Id&&o.Version==version&&o.State=="Confirmed","Original order custody/state/version required");
    private static async Task NoPending(Sql s,Guid shift)=>Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_exchange WHERE branch_id=@b AND shift_id=@id AND state='Pending' UNION ALL SELECT 1 FROM sales_drawer_operation WHERE branch_id=@b AND shift_id=@id AND state='Pending' UNION ALL SELECT 1 FROM sales_mixed_intent WHERE branch_id=@b AND shift_id=@id AND state='Pending')",x=>x.GetBoolean(0),("id",shift)),"Unresolved cash exchange");
    private static async Task Clear(Sql s,Guid shift)
    {
        await NoPending(s,shift);
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_order o WHERE o.branch_id=@b AND o.shift_id=@id AND (o.state NOT IN ('Fulfilled','Voided') OR EXISTS(SELECT 1 FROM sales_tender t WHERE t.branch_id=o.branch_id AND t.sale_id=o.sale_id AND t.state='Pending')))",x=>x.GetBoolean(0),("id",shift)),"Unresolved order/payment obligations");
        // Offline and imports must remain disabled globally until W04 proves reconciliation fencing.
    }
    private static Task<long> PaidAmount(Sql s,Guid sale)=>s.One("SELECT COALESCE(sum(applied_centavos),0)::bigint FROM sales_tender WHERE branch_id=@b AND sale_id=@id AND state='Confirmed'",x=>x.GetInt64(0),("id",sale));
    private static async Task Paid(Sql s,Order o)
    {
        var paid=await PaidAmount(s,o.Id);
        if(paid==o.Bill.Total)return;
        Must(await HasCreditPrepEntitlement(s,o,paid),"Full confirmed payment required");
    }
    // Advisory preflight, not a guarantee that posting will remain available.
    // ERP still validates mapping/accounts/period in the completion transaction.
    private static async Task OpenPostingPeriod(Sql s,DateOnly day)
    {
        await s.One("SELECT period_id FROM erp_period WHERE branch_id=@b AND @day BETWEEN start_date AND end_date AND NOT locked FOR SHARE",x=>x.GetGuid(0),("day",day));
    }
    private static Task<(Guid Debit,Guid Credit)> PostingAccounts(Sql s,string kind)=>s.One("SELECT p.debit_account_id,p.credit_account_id FROM erp_posting_map p JOIN erp_account d ON d.branch_id=p.branch_id AND d.account_id=p.debit_account_id JOIN erp_account c ON c.branch_id=p.branch_id AND c.account_id=p.credit_account_id WHERE p.branch_id=@b AND p.posting_type=@kind AND p.policy_approved AND d.active AND c.active AND p.debit_account_id<>p.credit_account_id",x=>(x.GetGuid(0),x.GetGuid(1)),("kind",kind));
    private static async Task PreflightDrawer(Sql s,Shift sh,string kind)
    {
        await OpenPostingPeriod(s,sh.Day);
        var drawer=await PostingAccounts(s,"tender_cash");
        var map=await PostingAccounts(s,kind switch{"CashIn"=>"drawer_cash_in","CashOut"=>"drawer_cash_out","Drop"=>"drawer_drop","Expense"=>"cash_expense",_=>throw new ArgumentException("Unknown drawer kind")});
        Must((kind=="CashIn"?map.Debit:map.Credit)==drawer.Debit,"Drawer control mapping mismatch");
    }
    private static async Task PreflightReversal(Sql s,Shift sh,Guid journal,long amount)
    {
        await OpenPostingPeriod(s,sh.Day);
        Must(await s.One("SELECT count(*)>=2 AND COALESCE(sum(l.debit_centavos),0)=@amount AND COALESCE(sum(l.credit_centavos),0)=@amount AND COALESCE(bool_and(a.active),false) FROM erp_journal_line l JOIN erp_account a ON a.branch_id=l.branch_id AND a.account_id=l.account_id WHERE l.branch_id=@b AND l.journal_id=@id",x=>x.GetBoolean(0),("id",journal),("amount",amount)),"Historical reversal accounts or amount unavailable");
    }
    private static Task<long> Expected(Sql s,Shift sh)=>s.One("SELECT (@opening+COALESCE(sum(direction*amount_centavos),0))::bigint FROM sales_cash_movement WHERE branch_id=@b AND shift_id=@id",x=>x.GetInt64(0),("opening",sh.Opening),("id",sh.Id));
    private static Task Bump(Sql s,Shift sh,string state)=>s.Change("UPDATE sales_shift SET version=version+1,state=@state WHERE branch_id=@b AND shift_id=@id AND version=@v",("state",state),("id",sh.Id),("v",sh.Version));
    private static Task Bump(Sql s,Order o,string state)=>s.Change("UPDATE sales_order SET version=version+1,state=@state WHERE branch_id=@b AND sale_id=@id AND version=@v",("state",state),("id",o.Id),("v",o.Version));
    private static Task Move(Sql s,Shift sh,Guid source,string kind,long amount,short sign,string reason)=>s.Change("INSERT INTO sales_cash_movement(branch_id,movement_id,shift_id,source_id,actor_id,movement_type,amount_centavos,direction,reason,occurred_at) VALUES(@b,@source,@shift,@source,@actor,@kind,@amount,@sign,@reason,now())",("source",source),("shift",sh.Id),("actor",s.Actor),("kind",kind),("amount",amount),("sign",sign),("reason",reason));
    private static ShiftView View(Shift sh,string state)=>new(sh.Id,sh.Epoch,checked(sh.Version+1),state);
    private static SaleView View(Order o,string state,Guid? journal=null,long? cost=null)=>new(o.Id,checked(o.Version+1),state,o.Bill.Total,journal,cost);

    public Task<MutationOutcome> OpenAsync(BranchScope scope,SalesRequest r,OpenDrawer c,CancellationToken ct=default)=>Run(scope,r,"open",c.ShiftId,c,async(w,s,t)=>{
        Id(c.DrawerId);Id(c.TerminalId);
        var regLabel=await s.One("SELECT COALESCE(NULLIF(trim(label),''),'Drawer '||left(drawer_id::text,8)) FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND terminal_id=@terminal AND enabled FOR UPDATE",x=>x.GetString(0),("drawer",c.DrawerId),("terminal",c.TerminalId));
        await RegisterContextFor(s,c.DrawerId);
        var openActor=CafePosShiftLifecycleAdapter.BuildActor(s.Actor,canOperate:true,canSupervise:false);
        CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.OpenShift(
            PosShiftRecord.InitialClosed(),
            openActor,
            new OpenShiftRequest(CafePosShiftLifecycleAdapter.ToEngineId(c.ShiftId),regLabel,c.OpeningCentavos,ExpectedVersion:0)));
        var funding=await RequireOpeningFunding(w,s,c);
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_shift WHERE branch_id=@b AND (drawer_id=@drawer OR terminal_id=@terminal OR cashier_id=@actor) AND state<>'Closed')",x=>x.GetBoolean(0),("drawer",c.DrawerId),("terminal",c.TerminalId),("actor",s.Actor)),"Active custody exists");
        var epoch=await s.One("SELECT COALESCE(max(custody_epoch),0)+1 FROM sales_shift WHERE branch_id=@b AND drawer_id=@drawer",x=>x.GetInt64(0),("drawer",c.DrawerId));
        await s.Change("INSERT INTO sales_shift(branch_id,shift_id,drawer_id,terminal_id,cashier_id,business_date,opened_at,version,custody_epoch,state,opening_centavos) VALUES(@b,@id,@drawer,@terminal,@actor,(now() AT TIME ZONE 'Asia/Manila')::date,now(),1,@epoch,'Open',@opening)",("id",c.ShiftId),("drawer",c.DrawerId),("terminal",c.TerminalId),("actor",s.Actor),("epoch",epoch),("opening",c.OpeningCentavos));
        await RecordOpeningFunding(s,c,funding);
        await RecordShiftAttendanceLink(s,c.ShiftId);
        return new ShiftView(c.ShiftId,epoch,1,"Open");
    },ct);

    public Task<MutationOutcome> ConfirmAsync(BranchScope scope,SalesRequest r,ConfirmOrder c,CancellationToken ct=default)=>
        Run(scope,r,"confirm",c.SaleId,c,(w,s,t)=>FreezeCart(w,s,r,c.Custody,c.SaleId,new[]{new CartLine(c.VariantId,c.Revision,c.Quantity)},t),ct);
    public Task<MutationOutcome> ConfirmCartAsync(BranchScope scope,SalesRequest r,ConfirmCart c,CancellationToken ct=default)=>
        Run(scope,r,"confirm-cart",c.SaleId,c,(w,s,t)=>FreezeCart(w,s,r,c.Custody,c.SaleId,c.Lines,t),ct);
    private static decimal Quantity(decimal value)
    {
        Must(value>0&&value<1_000_000_000_000_000_000m&&decimal.Round(value,6)==value,"Stock precision or range");
        return value;
    }
    private static async Task<bool> IsNonStockService(Sql s,Guid variant)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var rows=await s.Read("SELECT strategy FROM sales_variant_stock_strategy p WHERE p.branch_id=@b AND p.variant_id=@id AND NOT EXISTS(SELECT 1 FROM sales_variant_stock_strategy n WHERE n.branch_id=p.branch_id AND n.prior_revision_id=p.revision_id)",r=>r.GetString(0),("id",variant));
        return rows.Count==1&&rows[0]=="non_stock_service";
#else
        await Task.CompletedTask;return false;
#endif
    }
    private static async Task<bool> HasStockReservation(Sql s,Guid sale)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        return await s.One("SELECT EXISTS(SELECT 1 FROM erp_reservation_order WHERE branch_id=@b AND order_id=@id)",r=>r.GetBoolean(0),("id",sale));
#else
        await Task.CompletedTask;return true;
#endif
    }
    private sealed record RegisterContext(string OperatingMode,Guid? StockLocationId,string FulfillmentStyle,HashSet<Guid>? AllowedVariants);
    private static async Task<RegisterContext> RegisterContextFor(Sql s,Guid drawerId)
    {
        var reg=await s.One("SELECT operating_mode,stock_location_id,fulfillment_style FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer",
            x=>(Mode:x.GetString(0),Loc:x.IsDBNull(1)?(Guid?)null:x.GetGuid(1),Fulfill:x.GetString(2)),("drawer",drawerId));
        if(reg.Mode!="PopUp")return new(reg.Mode,reg.Loc,reg.Fulfill,null);
        var stallRows=await s.Read("SELECT status,menu_variant_ids::text FROM sales_popup_stall WHERE branch_id=@b AND drawer_id=@drawer",
            x=>(Status:x.GetString(0),Menu:x.IsDBNull(1)?null:x.GetString(1)),("drawer",drawerId));
        Must(stallRows.Count==1&&stallRows[0].Status=="Active","Pop-up stall is not active");
        HashSet<Guid>? allowed=null;
        if(!string.IsNullOrWhiteSpace(stallRows[0].Menu))
        {
            var list=JsonSerializer.Deserialize<List<Guid>>(stallRows[0].Menu!,Json);
            if(list is {Count:>0})allowed=list.ToHashSet();
        }
        return new(reg.Mode,reg.Loc,reg.Fulfill,allowed);
    }

    private async Task<object> FreezeCart(PlatformWork w,Sql s,SalesRequest r,Custody custody,Guid sale,IReadOnlyList<CartLine> requested,CancellationToken t,DeliveryFee? delivery=null)
    {
        var sh=await Own(s,custody);await NoPending(s,sh.Id);
        var regCtx=await RegisterContextFor(s,sh.Drawer);
        Must(delivery is null||regCtx.OperatingMode!="PopUp","Delivery orders are not supported on pop-up stall registers");
        if(requested is null||requested.Count is <1 or >100||requested.Any(x=>x is null||x.Quantity is <1 or >10000))throw new ArgumentException("Cart requires 1–100 valid lines with quantity 1–10000");
        var lines=new List<BillLine>();
        Guid firstLoc=Guid.Empty,firstItem=Guid.Empty;
        // Reject conflicting revisions instead of combining stale catalog selections.
        foreach(var group in requested.GroupBy(x=>Id(x.VariantId)).OrderBy(x=>x.Key))
        {
            var first=group.First();Id(first.Revision);
            Must(group.All(x=>x.Quantity>0&&x.Revision==first.Revision&&SelectionKey(x)==SelectionKey(first)),"Invalid quantities or conflicting revisions");
            Must(regCtx.AllowedVariants is null||regCtx.AllowedVariants.Contains(first.VariantId),"Product is not enabled on this pop-up stall menu");
            int sold=group.Sum(x=>x.Quantity);Must(sold<=10000,"Quantity limit exceeded");
            var item=await s.One("SELECT revision_id,description,unit_centavos,location_id,item_id,units_per_item,recipe_version_id FROM sales_catalog WHERE branch_id=@b AND variant_id=@id AND enabled FOR SHARE",x=>new Catalog(x.GetGuid(0),x.GetString(1),x.GetInt64(2),x.GetGuid(3),x.GetGuid(4),x.GetDecimal(5),x.IsDBNull(6)?null:x.GetGuid(6)),("id",first.VariantId));
            Must(item.Revision==first.Revision&&item.Unit>0,"Invalid/stale catalog revision");
            var effectiveLoc=regCtx.StockLocationId??item.Location;
            if(firstLoc==Guid.Empty){firstLoc=effectiveLoc;firstItem=item.Item;}
            Component[] components;
            if(await IsNonStockService(s,first.VariantId))components=Array.Empty<Component>();
            else if(item.RecipeVersion is Guid recipeId)
            {
                var recipe=await s.One("SELECT min_sale_increment,yield_qty,lines_json FROM erp_recipe_version WHERE branch_id=@b AND version_id=@id",x=>new Recipe(x.GetDecimal(0),x.GetDecimal(1),JsonSerializer.Deserialize<List<Ingredient>>(x.GetString(2),Json)??throw new InvalidOperationException("Missing recipe lines")),("id",recipeId));
                var ready=ReadyRecipe.Publish(new RecipeVersion(recipeId,StockStrategy.RecipeDriven,Guid.Empty,recipe.Increment,recipe.Yield,recipe.Ingredients.Select(x=>new Demand(x.ItemId,x.Quantity)).ToArray()));
                components=ready.Freeze(sold).Select(x=>new Component(effectiveLoc,x.ItemId,Quantity(x.Quantity))).ToArray();
                foreach(var component in components)
                    Must(await s.One("SELECT EXISTS(SELECT 1 FROM erp_location l JOIN erp_item i ON i.branch_id=l.branch_id WHERE l.branch_id=@b AND l.location_id=@loc AND i.item_id=@item AND l.active AND i.active)",x=>x.GetBoolean(0),("loc",component.LocationId),("item",component.ItemId)),"Inactive recipe component");
            }
            else components=new[]{new Component(effectiveLoc,item.Item,Quantity(checked(item.PerItem*sold)))};
            var label=await FreezeMenuLabel(s,first.VariantId);var description=label is null?item.Description:label.ProductName+" — "+label.Size;
            if(delivery is not null)await RequireDeliveryChannelEnabled(s,first.VariantId);
            var station=await FreezeKitchenStation(s,first.VariantId);
            var modifiers=await FreezeModifiers(s,first,sold,regCtx.StockLocationId);var unit=checked(item.Unit+modifiers.UnitCentavos);
            lines.Add(new BillLine(first.VariantId,first.Revision,description+modifiers.Suffix,sold,unit,checked(unit*sold),item.RecipeVersion,components.Concat(modifiers.Components).ToArray())
                {MenuLabel=label,KitchenStation=station,ModifierRevisionId=modifiers.RevisionId,Modifiers=modifiers.RevisionId is null?null:modifiers.Options});
        }
        var demands=new List<StockDemand>();
        foreach(var group in lines.SelectMany(x=>x.Components).GroupBy(x=>new StockKey(x.LocationId,x.ItemId)).OrderBy(x=>x.Key.LocationId).ThenBy(x=>x.Key.ItemId))
        {
            var quantity=Quantity(group.Sum(x=>x.Quantity));
            var v=await s.One("SELECT version FROM erp_stock_balance WHERE branch_id=@b AND location_id=@loc AND item_id=@item FOR UPDATE",x=>x.GetInt64(0),("loc",group.Key.LocationId),("item",group.Key.ItemId));
            demands.Add(new StockDemand(group.Key,quantity,v));
        }
        var line=lines[0];var component0=line.Components.FirstOrDefault()??new Component(firstLoc,firstItem,0m);
        var bill=new Bill(line.VariantId,line.Revision,lines.Count==1?line.Description:"Cart ("+lines.Count+" variants)",lines.Sum(x=>x.Quantity),lines.Count==1?line.UnitCentavos:0,checked(lines.Sum(x=>x.TotalCentavos)+(delivery?.FeeCentavos??0)),component0.LocationId,component0.ItemId,component0.Quantity,lines,delivery);
        await s.Change("INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot,confirmed_at) VALUES(@b,@id,@shift,'Confirmed',1,CAST(@bill AS jsonb),now())",("id",sale),("shift",sh.Id),("bill",JsonSerializer.Serialize(bill,Json)));
        if(demands.Count>0)await erp.ReserveAsync(w,new ReserveStock(r.SourceId,sale,sale,demands),t);
        return new SaleView(sale,1,"Confirmed",bill.Total);
    }

    private static Task Intent(Sql s,Shift sh,Order o,Guid exchange,string kind,long received,long change,long applied)=>s.Change("INSERT INTO sales_exchange(branch_id,exchange_id,shift_id,sale_id,custody_epoch,actor_id,terminal_id,kind,received_centavos,change_centavos,applied_centavos,state,created_at) VALUES(@b,@id,@shift,@sale,@epoch,@actor,@terminal,@kind,@received,@change,@applied,'Pending',now())",("id",Id(exchange)),("shift",sh.Id),("sale",o.Id),("epoch",sh.Epoch),("actor",s.Actor),("terminal",sh.Terminal),("kind",kind),("received",received),("change",change),("applied",applied));
    private static async Task<Exchange> ExchangeBy(Sql s,Shift sh,Order o,Guid id,string kind)
    {
        var e=await s.One("SELECT exchange_id,shift_id,sale_id,custody_epoch,actor_id,terminal_id,kind,received_centavos,change_centavos,applied_centavos,state FROM sales_exchange WHERE branch_id=@b AND exchange_id=@id FOR UPDATE",x=>new Exchange(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetInt64(3),x.GetGuid(4),x.GetGuid(5),x.GetString(6),x.GetInt64(7),x.GetInt64(8),x.GetInt64(9),x.GetString(10)),("id",id));
        Must(e.Shift==sh.Id&&e.Sale==o.Id&&e.Epoch==sh.Epoch&&e.Actor==s.Actor&&e.Terminal==sh.Terminal&&e.Kind==kind&&e.State=="Pending","Exchange mismatch");return e;
    }
    private static Task Applied(Sql s,Exchange e)=>s.Change("UPDATE sales_exchange SET state='Applied',completed_at=now() WHERE branch_id=@b AND exchange_id=@id AND state='Pending'",("id",e.Id));
    // Cash covers the entire remaining confirmed balance; durable intent precedes physical receipt/change.
    public Task<MutationOutcome> BeginCashAsync(BranchScope scope,SalesRequest r,CashIntent c,CancellationToken ct=default)=>Run(scope,r,"cash-intent",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);
        await NoEvidencePending(s,o.Id);
        long remaining=checked(o.Bill.Total-await PaidAmount(s,o.Id));
        Must(remaining>0&&c.ReceivedCentavos>=remaining,"Cash must cover outstanding balance");
        var change=checked(c.ReceivedCentavos-remaining);
        await OpenPostingPeriod(s,sh.Day);await PostingAccounts(s,"tender_cash");
        await Intent(s,sh,o,c.ExchangeId,"Cash",c.ReceivedCentavos,change,remaining);await Bump(s,sh,"Open");
        return new ExchangeView(c.ExchangeId,checked(sh.Version+1),c.ReceivedCentavos,change,remaining);
    },ct);
    // Completion is a human attestation, not automatic physical cash movement. Retry never dispenses change.
    public Task<MutationOutcome> CompleteCashAsync(BranchScope scope,SalesRequest r,CompleteCash c,CancellationToken ct=default)=>Run(scope,r,"cash-complete",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);var e=await ExchangeBy(s,sh,o,c.ExchangeId,"Cash");
        await NoEvidencePending(s,o.Id);
        Must(e.Applied==checked(o.Bill.Total-await PaidAmount(s,o.Id))&&e.Received-e.Change==e.Applied,"Invalid cash intent");
        var post=await erp.PostAsync(w,new PostTender(e.Id,o.Id,TenderPosting.Cash,e.Applied,sh.Day),t);Must(post.JournalId.HasValue,"Missing journal");
        await s.Change("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos) VALUES(@b,@id,@sale,'Cash','Confirmed',@amount,@received)",("id",e.Id),("sale",o.Id),("amount",e.Applied),("received",e.Received));
        await Move(s,sh,e.Id,"Sale",e.Applied,1,"Cash exchange attested");await Applied(s,e);await Bump(s,sh,"Open");await Bump(s,o,"Confirmed");
        await Ticket(w,s,o,t);
        return View(o,"Confirmed",post.JournalId);
    },ct);
    private static async Task Ticket(PlatformWork w,Sql s,Order o,CancellationToken t)
    {
        await Paid(s,o);await NoEvidencePending(s,o.Id);
        var items=o.Bill.Lines?.Select(x=>new{x.Description,x.Quantity}).ToArray()??new[]{new{o.Bill.Description,o.Bill.Quantity}};
        var payload=JsonSerializer.Serialize(new{saleId=o.Id,ticketId=o.Id,description=o.Bill.Description,quantity=o.Bill.Quantity,lines=items},Json);
        await w.AppendEventAsync("sales.kitchen-ticket",payload,t);
        var outbox=w.Db.Outbox.Local.Single(x=>x.BranchId==s.Branch&&x.Type=="sales.kitchen-ticket"&&x.Payload==payload);
        await w.Db.SaveChangesAsync(t);
        await s.Change("INSERT INTO sales_ticket(branch_id,sale_id,outbox_id) VALUES(@b,@sale,@outbox)",("sale",o.Id),("outbox",outbox.Id));
        var hasPrintLog=await s.One("SELECT to_regclass('public.sales_ticket_print_log') IS NOT NULL",x=>x.GetBoolean(0));
        if(hasPrintLog&&!await s.One("SELECT EXISTS(SELECT 1 FROM sales_ticket_print_log WHERE branch_id=@b AND sale_id=@sale AND document_kind='CustomerReceipt')",x=>x.GetBoolean(0),("sale",o.Id)))
        {
            var nextSeq=await s.One("SELECT COALESCE(max(sequence_number),0)+1 FROM sales_ticket_print_log WHERE branch_id=@b AND document_kind='CustomerReceipt'",x=>x.GetInt64(0));
            var tenders=await s.Read("SELECT kind,COALESCE(channel,''),applied_centavos,received_centavos,COALESCE(evidence_reference,'') FROM sales_tender WHERE branch_id=@b AND sale_id=@sale AND state='Confirmed' ORDER BY tender_id",
                x=>new{kind=x.GetString(0),channel=x.GetString(1),appliedCentavos=x.GetInt64(2),receivedCentavos=x.GetInt64(3),reference=x.GetString(4)},("sale",o.Id));
            var receiptDigest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{classification="INTERNAL NON-FISCAL CUSTOMER RECEIPT",saleId=o.Id,sequenceNumber=nextSeq,totalCentavos=o.Bill.Total,tenders},Json))));
            await s.Change("INSERT INTO sales_ticket_print_log(branch_id,print_id,sale_id,document_kind,sequence_number,is_reprint,reason,sha256,source_id,actor) VALUES(@b,@pid,@sale,'CustomerReceipt',@seq,false,'Authoritative sale receipt',@sha,@source,@actor)",
                ("pid",Guid.NewGuid()),("sale",o.Id),("seq",nextSeq),("sha",receiptDigest),("source",Guid.NewGuid()),("actor",s.Actor));
        }
    }
    private static async Task NoEvidencePending(Sql s,Guid sale)=>Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_tender WHERE branch_id=@b AND sale_id=@id AND state='Pending')",x=>x.GetBoolean(0),("id",sale)),"Electronic evidence pending");
    // Ordinary electronic tender verified and attested by the paired cashier without routine manager dependency.
    public Task<MutationOutcome> ConfirmElectronicAsync(BranchScope scope,SalesRequest r,ConfirmElectronic c,CancellationToken ct=default)=>Run(scope,r,"electronic-confirm",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);await NoEvidencePending(s,o.Id);
        var channel=c.Channel?.Trim().ToUpperInvariant();var evidence=c.EvidenceReference?.Trim().ToUpperInvariant();
        if(channel is not ("GCASH" or "MAYA" or "CARD" or "BANK")||string.IsNullOrWhiteSpace(evidence)||evidence.Length>160)throw new ArgumentException("Supported channel and evidence reference required");
        Must(c.VerifiedMerchantEvidence,"Cashier must confirm merchant payment evidence before recording tender");
        long paid=await PaidAmount(s,o.Id);Must(c.AmountCentavos>0&&c.AmountCentavos<=checked(o.Bill.Total-paid),"Tender exceeds outstanding balance");
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_tender WHERE branch_id=@b AND channel=@channel AND evidence_reference=@evidence)",x=>x.GetBoolean(0),("channel",channel),("evidence",evidence)),"Duplicate electronic transaction reference");
        await OpenPostingPeriod(s,sh.Day);
        var posting=await erp.PostAsync(w,new PostTender(Id(c.TenderId),o.Id,TenderPosting.ManualClearing,c.AmountCentavos,sh.Day),t);
        Must(posting.JournalId.HasValue,"Missing clearing posting");
        await s.Change("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference,confirmer_id) VALUES(@b,@id,@sale,'ManualClearing','Confirmed',@amount,@amount,@channel,@evidence,@actor)",
            ("id",c.TenderId),("sale",o.Id),("amount",c.AmountCentavos),("channel",channel),("evidence",evidence),("actor",s.Actor));
        paid=checked(paid+c.AmountCentavos);
        await Bump(s,o,"Confirmed");
        if(paid==o.Bill.Total)await Ticket(w,s,o,t);
        return new TenderView(o.Id,checked(o.Version+1),c.TenderId,"Confirmed",paid,checked(o.Bill.Total-paid),paid==o.Bill.Total);
    },ct);
    // Manual evidence is never a bank settlement. One pending evidence at a time, branch/channel/reference unique.
    public Task<MutationOutcome> SubmitEvidenceAsync(BranchScope scope,SalesRequest r,SubmitEvidence c,CancellationToken ct=default)=>Run(scope,r,"evidence-submit",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);await NoEvidencePending(s,o.Id);
        var channel=c.Channel?.Trim().ToUpperInvariant();var evidence=c.EvidenceReference?.Trim().ToUpperInvariant();
        if(channel is not ("GCASH" or "MAYA" or "CARD" or "BANK")||string.IsNullOrWhiteSpace(evidence)||evidence.Length>160)throw new ArgumentException("Supported channel and evidence reference required");
        long paid=await PaidAmount(s,o.Id);Must(c.AmountCentavos>0&&c.AmountCentavos<=checked(o.Bill.Total-paid),"Tender exceeds outstanding balance");
        await s.Change("INSERT INTO sales_tender(branch_id,tender_id,sale_id,kind,state,applied_centavos,received_centavos,channel,evidence_reference) VALUES(@b,@id,@sale,'ManualClearing','Pending',@amount,@amount,@channel,@evidence)",("id",Id(c.TenderId)),("sale",o.Id),("amount",c.AmountCentavos),("channel",channel),("evidence",evidence));
        await Bump(s,o,"Confirmed");
        return new TenderView(o.Id,checked(o.Version+1),c.TenderId,"Pending",paid,checked(o.Bill.Total-paid),false);
    },ct);
    public Task<MutationOutcome> ResolveEvidenceAsync(BranchScope scope,SalesRequest r,ResolveEvidence c,CancellationToken ct=default)=>Run(scope,r,"evidence-resolve",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);var sh=await ShiftBy(s,o.Shift);
        Must(sh.State=="Open"&&sh.Cashier!=s.Actor&&o.State=="Confirmed"&&o.Version==c.SaleVersion,"Independent current evidence review required");
        await NoPending(s,sh.Id);var reason=Reason(c.Reason);
        var tender=await s.One("SELECT tender_id,applied_centavos,state FROM sales_tender WHERE branch_id=@b AND sale_id=@sale AND tender_id=@id AND kind='ManualClearing' FOR UPDATE",x=>new Electronic(x.GetGuid(0),x.GetInt64(1),x.GetString(2)),("sale",o.Id),("id",c.TenderId));
        Must(tender.State=="Pending","Evidence already resolved");
        long paid=await PaidAmount(s,o.Id);Must(tender.Amount<=checked(o.Bill.Total-paid),"Tender exceeds balance");
        string state=c.Confirm?"Confirmed":"Rejected";
        if(c.Confirm)
        {
            var posting=await erp.PostAsync(w,new PostTender(tender.Id,o.Id,TenderPosting.ManualClearing,tender.Amount,sh.Day),t);
            Must(posting.JournalId.HasValue,"Missing clearing posting");paid=checked(paid+tender.Amount);
        }
        // Reject only after independent verification of no payment/duplicate reference; not a reversal.
        await s.Change("UPDATE sales_tender SET state=@state,confirmer_id=@actor WHERE branch_id=@b AND sale_id=@sale AND tender_id=@id AND state='Pending'",("state",state),("actor",s.Actor),("sale",o.Id),("id",tender.Id));
        w.AppendAudit("sales.evidence-review",tender.Id.ToString("D"),reason,r.SourceId.ToString("D"));
        await Bump(s,o,"Confirmed");
        if(paid==o.Bill.Total)await Ticket(w,s,o,t);
        return new TenderView(o.Id,checked(o.Version+1),tender.Id,state,paid,checked(o.Bill.Total-paid),paid==o.Bill.Total);
    },ct);
    public Task<MutationOutcome> AcknowledgeAsync(BranchScope scope,SalesRequest r,KitchenDelivery c,CancellationToken ct=default)=>Run(scope,r,"kitchen-ack",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);Must(o.State=="Confirmed"&&o.Version==c.Version,"Ticket stale");await Paid(s,o);await NoPending(s,o.Shift);
        await s.Change("UPDATE sales_ticket SET delivered_at=now(),delivered_by=@actor,delivery_source=@source WHERE branch_id=@b AND sale_id=@id AND outbox_id=@outbox AND delivered_at IS NULL",("actor",s.Actor),("source",r.SourceId),("id",o.Id),("outbox",Id(c.OutboxId)));
        await Bump(s,o,"Confirmed");return new KitchenView(o.Id,checked(o.Version+1),"Confirmed");
    },ct);
    public Task<MutationOutcome> PrepareAsync(BranchScope scope,SalesRequest r,KitchenStep c,CancellationToken ct=default)=>Run(scope,r,"prepare",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);Must(o.State=="Confirmed"&&o.Version==c.Version,"Order stale");await Paid(s,o);
        var sh=await ShiftBy(s,o.Shift);Must(sh.State=="Open","Shift not open");await NoPending(s,sh.Id);
        await s.One("SELECT sale_id FROM sales_ticket WHERE branch_id=@b AND sale_id=@id AND delivered_at IS NOT NULL AND delivered_by IS NOT NULL AND delivery_source IS NOT NULL FOR UPDATE",x=>x.GetGuid(0),("id",o.Id));
        if(await HasStockReservation(s,o.Id))
        {
            var consumed=await erp.ConsumeAsync(w,new FinishReservation(r.SourceId,o.Id,sh.Day),t);Must(consumed.CostCentavos==0||consumed.JournalId.HasValue,"Missing COGS");
        }
        await Bump(s,o,"Preparing");await w.AppendEventAsync("sales.preparing",JsonSerializer.Serialize(new{saleId=o.Id},Json),t);
        return new KitchenView(o.Id,checked(o.Version+1),"Preparing");
    },ct);
    private Task<MutationOutcome> Advance(BranchScope scope,SalesRequest r,KitchenStep c,string action,string from,string to,CancellationToken ct)=>Run(scope,r,action,c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);Must(o.State==from&&o.Version==c.Version,"State/version conflict");await Paid(s,o);await NoPending(s,o.Shift);
        if(action=="fulfill"&&o.Bill.Delivery is not null)throw new InvalidOperationException("Delivery requires actual dispatch and delivery confirmation");
        await Bump(s,o,to);await w.AppendEventAsync("sales."+action,JsonSerializer.Serialize(new{saleId=o.Id},Json),t);if(action=="ready")return new KitchenView(o.Id,checked(o.Version+1),to);return View(o,to);
    },ct);
    public Task<MutationOutcome> ReadyAsync(BranchScope scope,SalesRequest r,KitchenStep c,CancellationToken ct=default)=>Advance(scope,r,c,"ready","Preparing","Ready",ct);
    public Task<MutationOutcome> FulfillAsync(BranchScope scope,SalesRequest r,KitchenStep c,CancellationToken ct=default)=>Run(scope,r,"fulfill",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);Must(o.Version==c.Version,"State/version conflict");await Paid(s,o);await NoPending(s,o.Shift);
        if(o.Bill.Delivery is not null)throw new InvalidOperationException("Delivery requires actual dispatch and delivery confirmation");
        if(o.State=="Ready")
        {
            await Bump(s,o,"Fulfilled");await w.AppendEventAsync("sales.fulfill",JsonSerializer.Serialize(new{saleId=o.Id},Json),t);
            return View(o,"Fulfilled");
        }
        // Solo Pop-Up Bar (DirectCounter): allow 1-tap serve & stock consumption directly from Confirmed paid order.
        var sh=await ShiftBy(s,o.Shift);
        var regCtx=await RegisterContextFor(s,sh.Drawer);
        Must(o.State=="Confirmed"&&sh.State=="Open"&&regCtx.OperatingMode=="PopUp"&&regCtx.FulfillmentStyle=="DirectCounter","State/version conflict");
        await s.Change("UPDATE sales_ticket SET delivered_at=COALESCE(delivered_at,now()),delivered_by=COALESCE(delivered_by,@actor),delivery_source=COALESCE(delivery_source,@source) WHERE branch_id=@b AND sale_id=@id",("actor",s.Actor),("source",r.SourceId),("id",o.Id));
        if(await HasStockReservation(s,o.Id))
        {
            var consumed=await erp.ConsumeAsync(w,new FinishReservation(r.SourceId,o.Id,sh.Day),t);Must(consumed.CostCentavos==0||consumed.JournalId.HasValue,"Missing COGS");
        }
        await Bump(s,o,"Fulfilled");
        await w.AppendEventAsync("sales.fulfill",JsonSerializer.Serialize(new{saleId=o.Id,directCounter=true},Json),t);
        return View(o,"Fulfilled");
    },ct);

    // Counting projection does not expose expected cash or movements, including replay responses.
    public Task<ShiftView> BlindViewAsync(BranchScope scope,Custody c,CancellationToken ct=default)
    {
        if(scope.Feature!="sales"||scope.Action!="blind-view")throw new UnauthorizedAccessException();
        return tx.ExecuteAsync(scope,async(w,t)=>{
            var s=new Sql(w,t);
            var sh=await ShiftBy(s,c.ShiftId);
            Must(sh.Cashier==s.Actor&&sh.Terminal==c.TerminalId&&sh.Epoch==c.Epoch&&sh.Version==c.Version&&sh.State is "Open" or "ClosingBlindCount","Original custody/version/epoch required");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_register WHERE branch_id=@b AND drawer_id=@drawer AND terminal_id=@terminal AND enabled)",x=>x.GetBoolean(0),("drawer",sh.Drawer),("terminal",sh.Terminal)),"Register unavailable");
            return new ShiftView(sh.Id,sh.Epoch,sh.Version,sh.State);
        },ct);
    }
    public Task<MutationOutcome> CountAsync(BranchScope scope,SalesRequest r,BlindCount c,CancellationToken ct=default)=>Run(scope,r,"count",c.Custody.ShiftId,c,async(w,s,t)=>{
        var shRow=await OwnLifecycle(s,c.Custody);
        var sh=new Shift(shRow.ShiftId,shRow.DrawerId,shRow.TerminalId,shRow.CashierId,shRow.BusinessDate,shRow.Version,shRow.Epoch,shRow.State,shRow.OpeningCentavos);
        var actor=CafePosShiftLifecycleAdapter.BuildActor(s.Actor,canOperate:true,canSupervise:false);
        var record=ToEngineRecord(shRow);
        if(shRow.State=="Open"&&!c.RequireInitiated)
        {
            record=CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.InitiateClose(
                record,actor,new InitiateCloseRequest("End-of-shift close",ExpectedVersion:c.Custody.Version)));
        }
        var expected=await Expected(s,sh);
        var expectedVersion=shRow.State=="Open"&&!c.RequireInitiated?record.Version:c.Custody.Version;
        CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.SubmitBlindCount(
            record,actor,new SubmitBlindCountRequest(c.ActualCentavos,0,ExpectedVersion:expectedVersion),expected));
        await Clear(s,sh.Id);
        var v=checked(sh.Version+1);
        await s.Change("INSERT INTO sales_count(branch_id,shift_id,count_version,actor_id,actual_centavos,expected_centavos,occurred_at) VALUES(@b,@id,@v,@actor,@actual,@expected,now())",("id",sh.Id),("v",v),("actor",s.Actor),("actual",c.ActualCentavos),("expected",expected));
        await s.Change("UPDATE sales_shift SET version=version+1,state='Counted',close_reason=COALESCE(close_reason,'End-of-shift close'),close_initiated_at=COALESCE(close_initiated_at,now()) WHERE branch_id=@b AND shift_id=@id AND version=@v",("id",sh.Id),("v",sh.Version));
        return View(sh,"Counted");
    },ct);
    private static Task<Count> CountBy(Sql s,Shift sh)=>LatestCountBy(s,sh);
    private static string CloseDigest(Shift sh,Count c,string reason)=>Digest(new{action="close",sh.Id,sh.Epoch,sh.Cashier,c.Version,c.Actual,c.Expected,reason});
    private static string VoidDigest(Shift sh,Order o,Tender t,Guid exchange,string reason)=>Digest(new{action="void",sh.Id,sh.Epoch,sh.Cashier,sale=o.Id,o.Version,tender=t.Id,t.Journal,t.Amount,exchange,reason});
    private static Task Approve(Sql s,Shift sh,Guid? sale,Guid id,string action,string digest)=>s.Change("INSERT INTO sales_approval(branch_id,approval_id,shift_id,sale_id,action,request_digest,requested_by,approved_by,approved_session_id,expires_at) VALUES(@b,@id,@shift,@sale,@action,@digest,@requester,@manager,@session,now()+interval '10 minutes')",("id",Id(id)),("shift",sh.Id),("sale",sale),("action",action),("digest",digest),("requester",sh.Cashier),("manager",s.Actor),("session",s.Session));
    private async Task<Guid> CheckApproval(Sql s,Shift sh,Guid? sale,Guid id,string action,string digest,bool consume)
    {
        var a=await s.One("SELECT approved_by,approved_session_id,request_digest,requested_by,(expires_at>now() AND consumed_at IS NULL) FROM sales_approval WHERE branch_id=@b AND approval_id=@id AND shift_id=@shift AND sale_id IS NOT DISTINCT FROM @sale AND action=@action FOR UPDATE",x=>new Approval(x.GetGuid(0),x.GetGuid(1),x.GetString(2),x.GetGuid(3),x.GetBoolean(4)),("id",id),("shift",sh.Id),("sale",sale),("action",action));
        Must(a.Valid&&a.Digest==digest&&a.Requester==s.Actor&&a.Manager!=s.Actor,"Invalid/expired/reused approval");
        var current=await access.RequireAsync(a.Session,s.Branch,"sales",action=="void"?"approve_void":"approve-"+action,s.Token);
        Must(current is not null && current.ActorId==a.Manager,"Manager session or grant revoked");
        if(consume)await s.Change("UPDATE sales_approval SET consumed_at=now() WHERE branch_id=@b AND approval_id=@id AND consumed_at IS NULL",("id",id));
        return a.Manager;
    }
    public Task<CountReviewView> ReviewCountAsync(BranchScope scope,Guid shiftId,CancellationToken ct=default)
    {
        if(scope.Feature!="sales"||scope.Action!="close-review")throw new UnauthorizedAccessException();
        return tx.ExecuteAsync(scope,async(w,t)=>{
            var s=new Sql(w,t);var sh=await ShiftBy(s,shiftId);
            Must(sh.State is "Counted" or "ClosingAuthorization"&&sh.Cashier!=s.Actor,"Independent submitted count review required");
            var count=await CountBy(s,sh);
            return new CountReviewView(sh.Id,count.Version,count.Expected,count.Actual,checked(count.Actual-count.Expected));
        },ct);
    }
    public Task<MutationOutcome> ApproveCloseAsync(BranchScope scope,SalesRequest r,ApproveClose c,CancellationToken ct=default)=>Run(scope,r,"approve-close",c.ShiftId,c,async(w,s,t)=>{
        var sh=await ShiftBy(s,c.ShiftId);Must(sh.State is "Counted" or "ClosingAuthorization"&&sh.Cashier!=s.Actor,"Independent current count required");var count=await CountBy(s,sh);
        Must(count.Version==c.CountVersion,"Independent current count required");
        Must(count.Expected!=count.Actual,"No variance approval required");
        await RequireDiscrepancyInvestigationIfSignificant(s,sh,count);
        await Approve(s,sh,null,c.ApprovalId,"close",CloseDigest(sh,count,Reason(c.Reason)));return new ApprovalView(c.ApprovalId,"close");
    },ct);
    public Task<MutationOutcome> CloseAsync(BranchScope scope,SalesRequest r,CloseDrawer c,CancellationToken ct=default)=>Run(scope,r,"close",c.Custody.ShiftId,c,async(w,s,t)=>{
        var shRow=await OwnLifecycle(s,c.Custody);
        var sh=new Shift(shRow.ShiftId,shRow.DrawerId,shRow.TerminalId,shRow.CashierId,shRow.BusinessDate,shRow.Version,shRow.Epoch,shRow.State,shRow.OpeningCentavos);
        var count=await LatestCountOrDefault(s,sh.Id);
        var actor=CafePosShiftLifecycleAdapter.BuildActor(s.Actor,canOperate:true,canSupervise:false);
        var record=ToEngineRecord(shRow,count);
        if(shRow.State is not ("Counted" or "ClosingAuthorization")||count is null)
        {
            CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.FinalizeClose(
                record,actor,new FinalizeCloseRequest(c.Reason,ExpectedVersion:c.Custody.Version)));
        }
        Must(sh.Version==c.Custody.Version,"Original custody/version/epoch required");
        await Clear(s,sh.Id);
        Must(count!.Expected==await Expected(s,sh),"Count snapshot changed");
        Guid? manager=null;
        if(count.Expected!=count.Actual)
        {
            if(!c.ApprovalId.HasValue)
            {
                CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.FinalizeClose(
                    record with{State=PosShiftState.ClosingReconciliation},actor,new FinalizeCloseRequest(c.Reason,ExpectedVersion:c.Custody.Version)));
            }
            await RequireDiscrepancyInvestigationIfSignificant(s,sh,count);
            var closeReason=Reason(c.Reason);
            manager=await CheckApproval(s,sh,null,c.ApprovalId!.Value,"close",CloseDigest(sh,count,closeReason),true);
            var supervisor=CafePosShiftLifecycleAdapter.BuildActor(manager.Value,canOperate:false,canSupervise:true);
            CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.AuthorizeAndFinalizeClose(
                record with{State=PosShiftState.ClosingAuthorization},supervisor,new AuthorizeAndFinalizeRequest(closeReason,ExpectedVersion:c.Custody.Version)));
        }
        else
        {
            Must(c.ApprovalId is null,"Unexpected approval");
            CafePosShiftLifecycleAdapter.RequireTransitionSuccess(CafePosShiftLifecycleAdapter.Engine.FinalizeClose(
                record,actor,new FinalizeCloseRequest(c.Reason,ExpectedVersion:c.Custody.Version)));
        }
        await RecordDailyExpenseHandovers(s,sh,count,c.DailyExpenseHandovers,r.SourceId);
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var disposition=await RequireClosingDisposition(s,sh,count);
        await s.Change("INSERT INTO sales_close(branch_id,shift_id,count_version,closed_at,approved_by,disposition_policy_revision_id) VALUES(@b,@id,@v,now(),@manager,@disposition)",("id",sh.Id),("v",count.Version),("manager",manager),("disposition",disposition));
#else
        await s.Change("INSERT INTO sales_close(branch_id,shift_id,count_version,closed_at,approved_by) VALUES(@b,@id,@v,now(),@manager)",("id",sh.Id),("v",count.Version),("manager",manager));
#endif
        await Bump(s,sh,"Closed");
        await CreateShiftCloseSummaryAndPrintJobAsync(w,s,sh,count,manager,r.SourceId,string.IsNullOrWhiteSpace(c.Reason)?"Balanced shift close":Reason(c.Reason),t);
        return View(sh,"Closed");
    },ct);

    private static Task<Tender> SingleCash(Sql s,Order o)=>s.One("SELECT t.tender_id,t.applied_centavos,j.journal_id FROM sales_tender t JOIN erp_journal j ON j.branch_id=t.branch_id AND j.source_event_id=t.tender_id AND j.subject_id=t.sale_id AND j.posting_type='tender_cash' WHERE t.branch_id=@b AND t.sale_id=@id AND t.kind='Cash' AND t.state='Confirmed' FOR UPDATE OF t",x=>new Tender(x.GetGuid(0),x.GetInt64(1),x.GetGuid(2)),("id",o.Id));
    public Task<MutationOutcome> ApproveVoidAsync(BranchScope scope,SalesRequest r,ApproveVoid c,CancellationToken ct=default)=>Run(scope,r,"approve_void",c.SaleId,c,async(w,s,t)=>{
        var o=await OrderBy(s,c.SaleId);var sh=await ShiftBy(s,o.Shift);Must(o.Version==c.SaleVersion&&o.State=="Confirmed"&&sh.State=="Open"&&sh.Cashier!=s.Actor,"Independent pre-prep approval required");
        await NoPending(s,sh.Id);await NoEvidencePending(s,o.Id);
        var paid=await PaidAmount(s,o.Id);var reason=Reason(c.Reason);
        string digest;
        if(paid==0){Must(c.ExchangeId==Guid.Empty,"Unpaid void has no cash exchange");digest=UnpaidDigest(sh,o,reason);}
        else {await Paid(s,o);var tender=await SingleCash(s,o);Must(tender.Amount==o.Bill.Total,"Single full cash only");digest=VoidDigest(sh,o,tender,Id(c.ExchangeId),reason);}
        await Approve(s,sh,o.Id,c.ApprovalId,"void",digest);return new ApprovalView(c.ApprovalId,"void");
    },ct);
    public Task<MutationOutcome> BeginVoidAsync(BranchScope scope,SalesRequest r,VoidCash c,CancellationToken ct=default)=>Run(scope,r,"void-intent",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);var tender=await SingleCash(s,o);await Paid(s,o);
        Must(tender.Amount==o.Bill.Total&&await Expected(s,sh)>=tender.Amount,"Insufficient original drawer/unsupported tender");
        await CheckApproval(s,sh,o.Id,c.ApprovalId,"void",VoidDigest(sh,o,tender,c.ExchangeId,Reason(c.Reason)),false);
        await PreflightReversal(s,sh,tender.Journal,tender.Amount);
        await Intent(s,sh,o,c.ExchangeId,"Refund",0,tender.Amount,tender.Amount);await Bump(s,sh,"Open");
        return new ExchangeView(c.ExchangeId,checked(sh.Version+1),0,tender.Amount,tender.Amount);
    },ct);
    public Task<MutationOutcome> CompleteVoidAsync(BranchScope scope,SalesRequest r,VoidCash c,CancellationToken ct=default)=>Run(scope,r,"void-complete",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoMixedPending(s,sh.Id);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);var e=await ExchangeBy(s,sh,o,c.ExchangeId,"Refund");var tender=await SingleCash(s,o);await Paid(s,o);
        Must(e.Applied==tender.Amount&&e.Change==tender.Amount&&e.Received==0&&await Expected(s,sh)>=e.Applied,"Full original cash reversal only");
        var reason=Reason(c.Reason);var manager=await CheckApproval(s,sh,o.Id,c.ApprovalId,"void",VoidDigest(sh,o,tender,e.Id,reason),true);
        var rev=await erp.ReverseAsync(w,new ReverseTender(e.Id,tender.Journal,o.Id,e.Applied,c.ApprovalId,manager,reason,sh.Day),t);Must(rev.JournalId.HasValue,"Missing reversal journal");
        Must(r.SourceId!=e.Id,"Separate reversal and release sources required");
        if(await HasStockReservation(s,o.Id))await erp.ReleaseAsync(w,new FinishReservation(r.SourceId,o.Id,sh.Day),t);
        await s.Change("INSERT INTO sales_reversal(branch_id,reversal_id,original_tender_id,amount_centavos,actor_id,approved_by,approval_id,reason) VALUES(@b,@id,@tender,@amount,@actor,@manager,@approval,@reason)",("id",e.Id),("tender",tender.Id),("amount",e.Applied),("actor",s.Actor),("manager",manager),("approval",c.ApprovalId),("reason",reason));
        await Move(s,sh,e.Id,"Refund",e.Applied,-1,reason);await Applied(s,e);await Bump(s,sh,"Open");await Bump(s,o,"Voided");await CancelDeliveryOnVoid(s,o);
        await w.AppendEventAsync("sales.ticket-cancelled",JsonSerializer.Serialize(new{saleId=o.Id},Json),t);return View(o,"Voided",rev.JournalId);
    },ct);
    private static string UnpaidDigest(Shift sh,Order o,string reason)=>Digest(new{action="void-unpaid",sh.Id,sh.Epoch,sh.Cashier,sale=o.Id,o.Version,reason});
    public Task<MutationOutcome> VoidUnpaidAsync(BranchScope scope,SalesRequest r,UnpaidVoid c,CancellationToken ct=default)=>Run(scope,r,"void-unpaid",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var o=await OrderBy(s,c.SaleId);At(o,sh,c.SaleVersion);
        Must(await PaidAmount(s,o.Id)==0,"Paid order requires physical refund");
        Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_tender WHERE branch_id=@b AND sale_id=@id AND state='Pending')",x=>x.GetBoolean(0),("id",o.Id)),"Pending payment");
        await CheckApproval(s,sh,o.Id,c.ApprovalId,"void",UnpaidDigest(sh,o,Reason(c.Reason)),true);
        if(await HasStockReservation(s,o.Id))await erp.ReleaseAsync(w,new FinishReservation(r.SourceId,o.Id,sh.Day),t);
        await Bump(s,o,"Voided");await CancelDeliveryOnVoid(s,o);
        return View(o,"Voided");
    },ct);

    private static Task<Exchange> ReadPending(Sql s,Guid id)=>s.One("SELECT exchange_id,shift_id,sale_id,custody_epoch,actor_id,terminal_id,kind,received_centavos,change_centavos,applied_centavos,state FROM sales_exchange WHERE branch_id=@b AND exchange_id=@id AND state='Pending' FOR UPDATE",x=>new Exchange(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetInt64(3),x.GetGuid(4),x.GetGuid(5),x.GetString(6),x.GetInt64(7),x.GetInt64(8),x.GetInt64(9),x.GetString(10)),("id",id));
    private static string CancelDigest(Shift sh,Exchange e,string reason,string certification,string evidenceReference)=>
        Digest(new{action="exchange-cancel",sh.Id,sh.Epoch,sh.Cashier,sh.Version,exchange=e.Id,e.Sale,e.Kind,e.Received,e.Change,e.Applied,reason,certification,evidenceReference});
    // Supervisor certifies no physical exchange occurred, or all physical cash was returned.
    // Never invoke for an unresolved physical discrepancy. Such a discrepancy stays pending.
    public Task<MutationOutcome> ApproveExchangeCancelAsync(BranchScope scope,SalesRequest r,ApproveExchangeCancel c,CancellationToken ct=default)=>Run(scope,r,"approve-exchange-cancel",c.SaleId,c,async(w,s,t)=>{
        var sh=await ShiftBy(s,c.ShiftId);await NoMixedPending(s,sh.Id);var e=await ReadPending(s,c.ExchangeId);
        Must(sh.State=="Open"&&sh.Cashier!=s.Actor&&e.Shift==sh.Id&&e.Sale==c.SaleId&&e.Epoch==sh.Epoch,"Independent pending exchange review required");
        Must(c.Certification is "NoExchangeOccurred" or "CashReturned","Physical cash disposition certification required");
        var reason=Reason(c.Reason);var evidenceReference=Bounded(c.EvidenceReference,160);
        await Approve(s,sh,c.SaleId,c.ApprovalId,"exchange-cancel",CancelDigest(sh,e,reason,c.Certification,evidenceReference));
        await s.Change("INSERT INTO sales_exchange_cancel_evidence(branch_id,approval_id,shift_id,sale_id,exchange_id,shift_version,custody_epoch,certification,evidence_reference,reason) VALUES(@b,@approval,@shift,@sale,@exchange,@version,@epoch,@certification,@evidence,@reason)",
            ("approval",c.ApprovalId),("shift",sh.Id),("sale",c.SaleId),("exchange",e.Id),("version",sh.Version),("epoch",sh.Epoch),("certification",c.Certification),("evidence",evidenceReference),("reason",reason));
        return new ApprovalView(c.ApprovalId,"exchange-cancel");
    },ct);
    public Task<MutationOutcome> CancelExchangeAsync(BranchScope scope,SalesRequest r,CancelExchange c,CancellationToken ct=default)=>Run(scope,r,"exchange-cancel",c.SaleId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoMixedPending(s,sh.Id);var e=await ReadPending(s,c.ExchangeId);
        Must(e.Shift==sh.Id&&e.Sale==c.SaleId&&e.Epoch==sh.Epoch&&e.Actor==s.Actor&&e.Terminal==sh.Terminal,"Exchange custody mismatch");
        Must(c.Certification is "NoExchangeOccurred" or "CashReturned","Physical cash disposition certification required");
        var reason=Reason(c.Reason);var evidenceReference=Bounded(c.EvidenceReference,160);
        await s.One("SELECT approval_id FROM sales_exchange_cancel_evidence WHERE branch_id=@b AND approval_id=@approval AND shift_id=@shift AND sale_id=@sale AND exchange_id=@exchange AND certification=@certification AND evidence_reference=@evidence AND reason=@reason",
            x=>x.GetGuid(0),("approval",c.ApprovalId),("shift",sh.Id),("sale",c.SaleId),("exchange",e.Id),("certification",c.Certification),("evidence",evidenceReference),("reason",reason));
        var manager=await CheckApproval(s,sh,c.SaleId,c.ApprovalId,"exchange-cancel",CancelDigest(sh,e,reason,c.Certification,evidenceReference),true);
        await s.Change("UPDATE sales_exchange SET state='Cancelled',completed_at=now(),cancelled_by=@manager,cancellation_approval_id=@approval,cancellation_reason=@reason WHERE branch_id=@b AND exchange_id=@id AND state='Pending'",("manager",manager),("approval",c.ApprovalId),("reason",reason),("id",e.Id));
        await Bump(s,sh,"Open");return View(sh,"Open");
    },ct);

    // Drawer completion posts mapped ERP finance in the same transaction. Approval is consumed before physical movement.
    private static string TransferKind(string kind)=>kind is "CashIn" or "CashOut" or "Drop" or "Expense"?kind:throw new ArgumentException("Unsupported drawer operation");
    private static string DrawerDigest(Shift sh,Guid operation,string kind,long amount,string reason)
        =>DrawerIntentEncoding.OriginalApproval(sh.Id,sh.Epoch,sh.Version,sh.Cashier,sh.Terminal,operation,kind,amount,reason).Digest;
    private static async Task CheckTransfer(Sql s,Shift sh,string kind,long amount)
    {
        Must(amount>0,"Positive cash amount required");
        if(kind=="CashIn")_ = checked(await Expected(s,sh)+amount);
        else Must(await Expected(s,sh)>=amount,"Insufficient drawer cash");
    }
    public Task<MutationOutcome> ApproveDrawerOperationAsync(BranchScope scope,SalesRequest r,ApproveDrawerOperation c,CancellationToken ct=default)=>Run(scope,r,"approve-cash-operation",c.ShiftId,c,async(w,s,t)=>await ApproveDrawerOperationCore(s,c),ct);
    private async Task<ApprovalView> ApproveDrawerOperationCore(Sql s,ApproveDrawerOperation c)
    {
        var sh=await ShiftBy(s,c.ShiftId);
        Must(sh.State=="Open"&&sh.Version==c.ShiftVersion&&sh.Cashier!=s.Actor,"Independent current drawer approval required");
        await NoPending(s,sh.Id);var kind=TransferKind(c.Kind);var reason=Reason(c.Reason);
        await CheckTransfer(s,sh,kind,c.AmountCentavos);
        await Approve(s,sh,null,c.ApprovalId,"cash-operation",DrawerDigest(sh,Id(c.OperationId),kind,c.AmountCentavos,reason));
        return new ApprovalView(c.ApprovalId,"cash-operation");
    }
    public Task<MutationOutcome> BeginDrawerOperationAsync(BranchScope scope,SalesRequest r,BeginDrawerOperation c,CancellationToken ct=default)=>Run(scope,r,"drawer-operation-intent",c.Custody.ShiftId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var kind=TransferKind(c.Kind);var reason=Reason(c.Reason);
        await RequireExpenseRequestApproval(s,sh,c.OperationId,c.ApprovalId,kind,c.AmountCentavos,reason);
        await CheckTransfer(s,sh,kind,c.AmountCentavos);
        // Ordinary 02500 is independent. Installed prospective capture must never
        // silently fall back to ordinary intent without immutable mapping evidence.
        var capture=await HistoricalCaptureInstalled(s);
        if(capture)
        {
            _=HistoricalAdapter();
            await s.One("SELECT public.historical_preflight_capture(@b,@actor,@session,@shift,@version,@kind)",_=>true,("actor",s.Actor),("session",s.Session),("shift",sh.Id),("version",sh.Version),("kind",kind));
        }
        else await PreflightDrawer(s,sh,kind);
        var original=DrawerIntentEncoding.OriginalApproval(sh.Id,sh.Epoch,sh.Version,sh.Cashier,sh.Terminal,Id(c.OperationId),kind,c.AmountCentavos,reason);
        await CheckApproval(s,sh,null,c.ApprovalId,"cash-operation",original.Digest,true);
        await s.Change("INSERT INTO sales_drawer_operation(branch_id,operation_id,shift_id,custody_epoch,actor_id,terminal_id,kind,amount_centavos,reason,state,approval_id,created_at,finance_required) VALUES(@b,@id,@shift,@epoch,@actor,@terminal,@kind,@amount,@reason,'Pending',@approval,now(),true)",("id",c.OperationId),("shift",sh.Id),("epoch",sh.Epoch),("actor",s.Actor),("terminal",sh.Terminal),("kind",kind),("amount",c.AmountCentavos),("reason",reason),("approval",c.ApprovalId));
        if(capture)
        {
            var pending=DrawerIntentEncoding.Pending(c.OperationId,sh.Id,sh.Epoch,s.Actor,sh.Terminal,kind,c.AmountCentavos,reason,c.ApprovalId);
            var attested=await HistoricalAdapter().CaptureMappingAsync(w,new(c.OperationId,c.ApprovalId,sh.Version,original.Digest,pending.Digest,pending.Preimage,original.Preimage),t);
            Id(attested.MappingEvidenceId);
            Must(attested.CanonicalVersion==HistoricalDrawerCanonical.Version,"Invalid mapping attestation version");
            HistoricalDrawerRecoveryRules.RequireExactDigest(attested.MappingDigest,attested.MappingDigest);
        }
        await Bump(s,sh,"Open");
        return new DrawerOperationView(c.OperationId,checked(sh.Version+1),kind,c.AmountCentavos,"Pending");
    },ct);
    private static Task<DrawerOperation> DrawerOperationBy(Sql s,Guid id)=>s.One("SELECT operation_id,shift_id,custody_epoch,actor_id,terminal_id,kind,amount_centavos,reason,approval_id,state FROM sales_drawer_operation WHERE branch_id=@b AND operation_id=@id FOR UPDATE",x=>new DrawerOperation(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetGuid(3),x.GetGuid(4),x.GetString(5),x.GetInt64(6),x.GetString(7),x.GetGuid(8),x.GetString(9)),("id",id));
    private static void PendingDrawer(Shift sh,DrawerOperation operation)=>Must(operation.State=="Pending"&&operation.Shift==sh.Id&&operation.Epoch==sh.Epoch&&operation.Actor==sh.Cashier&&operation.Terminal==sh.Terminal,"Pending drawer operation mismatch");
    public Task<MutationOutcome> CompleteDrawerOperationAsync(BranchScope scope,SalesRequest r,FinishDrawerOperation c,CancellationToken ct=default)=>Run(scope,r,"drawer-operation-complete",c.Custody.ShiftId,c,async(w,s,t)=>{
        var sh=await Own(s,c.Custody);var operation=await DrawerOperationBy(s,c.OperationId);PendingDrawer(sh,operation);
        await CheckTransfer(s,sh,operation.Kind,operation.Amount);
        await Move(s,sh,operation.Id,operation.Kind,operation.Amount,(short)(operation.Kind=="CashIn"?1:-1),operation.Reason);
        await s.Change("UPDATE sales_drawer_operation SET state='Applied',completed_at=now() WHERE branch_id=@b AND operation_id=@id AND state='Pending'",("id",operation.Id));
        var posted=await finance.PostDrawerFinanceAsync(w,new PostDrawerFinance(operation.Id,operation.Id),t);
        Must(posted.JournalId.HasValue,"Missing drawer finance journal");
        await Bump(s,sh,"Open");
        await w.AppendEventAsync("sales.drawer-operation",JsonSerializer.Serialize(new{operationId=operation.Id,shiftId=sh.Id},Json),t);
        return new DrawerOperationView(operation.Id,checked(sh.Version+1),operation.Kind,operation.Amount,"Applied",posted.JournalId);
    },ct);
    // A separate manager action certifies no physical transfer occurred or it was fully returned.
    // If unresolved, leave Pending: neither count nor another exchange may proceed.
    public Task<MutationOutcome> CancelDrawerOperationAsync(BranchScope scope,SalesRequest r,CancelDrawerOperation c,CancellationToken ct=default)=>Run(scope,r,"drawer-operation-cancel",c.ShiftId,c,async(w,s,t)=>{
        var sh=await ShiftBy(s,c.ShiftId);var operation=await DrawerOperationBy(s,c.OperationId);PendingDrawer(sh,operation);
        Must(sh.State=="Open"&&sh.Version==c.ShiftVersion&&sh.Cashier!=s.Actor,"Independent current manager required");
        var reason=Reason(c.Reason);
        // Once an exact independent effect review exists, cancellation cannot contradict
        // the latest immutable observation. A fresh verified zero-net-effect review
        // (including fully returned cash) is required before the manager attests cancellation.
        // Same-time conflicting evidence fails closed. Ordinary unreviewed cancellation
        // remains the independent manager's explicit no-transfer/fully-returned attestation.
        Must(!await s.One("""
            SELECT EXISTS(
              SELECT 1 FROM sales_drawer_recovery_review e
              WHERE e.branch_id=@b AND e.operation_id=@id AND e.observation<>'NoEffect'
                AND e.created_at=(SELECT max(x.created_at) FROM sales_drawer_recovery_review x
                                  WHERE x.branch_id=e.branch_id AND x.operation_id=e.operation_id))
            """,x=>x.GetBoolean(0),("id",operation.Id)),"Latest exact drawer observation does not establish zero net effect");
        await s.Change("UPDATE sales_drawer_operation SET state='Cancelled',completed_at=now(),cancelled_by=@actor,cancellation_reason=@reason WHERE branch_id=@b AND operation_id=@id AND state='Pending'",("actor",s.Actor),("reason",reason),("id",operation.Id));
        w.AppendAudit("sales.drawer-operation-cancel",operation.Id.ToString("D"),reason,r.SourceId.ToString("D"));
        await Bump(s,sh,"Open");
        return new DrawerOperationView(operation.Id,checked(sh.Version+1),operation.Kind,operation.Amount,"Cancelled");
    },ct);

    private static async Task NoMixedPending(Sql s,Guid shift)=>Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_mixed_intent WHERE branch_id=@b AND shift_id=@id AND state='Pending')",x=>x.GetBoolean(0),("id",shift)),"Mixed refund requires dedicated recovery");
    private static ReverseMixedTenders NormalizeRefund(ReverseMixedTenders? c)
    {
        ArgumentNullException.ThrowIfNull(c);
        Id(c.SourceId);Id(c.SaleId);Id(c.ApprovalId);
        if(c.Lines is null||c.Lines.Count is <1 or >100||c.Lines.Any(x=>x is null))throw new ArgumentException("Original tender lines required");
        var lines=c.Lines.Select(x=>{
            Id(x.TenderId);Id(x.OriginalJournalId);Id(x.EvidenceId);
            if(x.AmountCentavos<=0||x.CashExchangeId.HasValue==!string.IsNullOrWhiteSpace(x.ExternalReference))throw new ArgumentException("Exact original tender and one evidence channel required");
            if(x.CashExchangeId is Guid e)Id(e);
            var reference=x.ExternalReference?.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
            if(reference is {Length:>128})throw new ArgumentException("Refund reference too long");
            return x with{ExternalReference=reference};
        }).OrderBy(x=>x.TenderId).ToArray();
        Must(lines.Select(x=>x.TenderId).Distinct().Count()==lines.Length&&lines.Select(x=>x.OriginalJournalId).Distinct().Count()==lines.Length&&lines.Select(x=>x.EvidenceId).Distinct().Count()==lines.Length&&lines.All(x=>x.EvidenceId!=c.SourceId&&x.EvidenceId!=c.ApprovalId),"Distinct original tenders and evidence required");
        Must(lines.Where(x=>x.CashExchangeId.HasValue).Select(x=>x.CashExchangeId).Distinct().Count()<=1,"One aggregate refund exchange required");
        Must(lines.Where(x=>x.ExternalReference!=null).Select(x=>x.ExternalReference).Distinct().Count()==lines.Count(x=>x.ExternalReference!=null),"Distinct external refund references required");
        return c with{Lines=lines,Reason=Reason(c.Reason)};
    }
    private async Task<Guid> MixedApproval(Sql s,ReverseMixedTenders c)
    {
        var digest=Digest(new{branch=s.Branch,requester=s.Actor,action="mixed_reversal",command=c});
        var a=await s.One("SELECT approved_by,approved_session_id,digest,requester_id,(expires_at>now() AND consumed_at IS NULL) FROM erp_finance_approval WHERE branch_id=@b AND approval_id=@id AND action='mixed_reversal' FOR UPDATE",x=>new Approval(x.GetGuid(0),x.GetGuid(1),x.GetString(2),x.GetGuid(3),x.GetBoolean(4)),("id",c.ApprovalId));
        if(!a.Valid||a.Digest!=digest||a.Requester!=s.Actor||a.Manager==s.Actor)throw new UnauthorizedAccessException("Exact live finance approval required");
        var grant=await access.RequireAsync(a.Session,s.Branch,"erp","approve_finance",s.Token);
        if(grant?.ActorId!=a.Manager)throw new UnauthorizedAccessException("Finance approver revoked");
        return a.Manager;
    }
    private static async Task ValidateRefund(Sql s,Shift sh,Order o,ReverseMixedTenders c)
    {
        At(o,sh,c.ExpectedSaleVersion);Must(c.BusinessDate==sh.Day,"Original business date required");await NoEvidencePending(s,o.Id);
        var paid=await PaidAmount(s,o.Id);Must(paid>0&&paid<=o.Bill.Total&&c.Lines.Sum(x=>x.AmountCentavos)==paid,"All original confirmed tenders required");
        var count=await s.One("SELECT count(*) FROM sales_tender WHERE branch_id=@b AND sale_id=@sale AND state='Confirmed'",x=>x.GetInt64(0),("sale",o.Id));
        Must(count==c.Lines.Count,"All original tenders required");
        foreach(var line in c.Lines)
        {
            var kind=line.CashExchangeId.HasValue?"Cash":"ManualClearing";
            Must(!await s.One("SELECT EXISTS(SELECT 1 FROM sales_tender_reversal_evidence WHERE branch_id=@b AND (evidence_id=@id OR (@reference<>\'\' AND upper(trim(external_reference))=@reference)))",x=>x.GetBoolean(0),("id",line.EvidenceId),("reference",line.ExternalReference??"")),"Refund evidence already used");
            Must(await s.One("SELECT EXISTS(SELECT 1 FROM sales_tender t JOIN erp_journal j ON j.branch_id=t.branch_id AND j.source_event_id=t.tender_id AND j.subject_id=t.sale_id WHERE t.branch_id=@b AND t.sale_id=@sale AND t.tender_id=@id AND t.kind=@kind AND t.state='Confirmed' AND t.applied_centavos=@amount AND j.journal_id=@journal AND j.reversal_of IS NULL AND j.posting_type=CASE WHEN t.kind='Cash' THEN 'tender_cash' ELSE 'tender_clearing' END AND NOT EXISTS(SELECT 1 FROM sales_reversal sr WHERE sr.branch_id=t.branch_id AND sr.original_tender_id=t.tender_id))",x=>x.GetBoolean(0),("sale",o.Id),("id",line.TenderId),("kind",kind),("amount",line.AmountCentavos),("journal",line.OriginalJournalId)),"Original tender mismatch");
        }
        await s.One("SELECT order_id FROM erp_reservation_order WHERE branch_id=@b AND order_id=@sale AND state='reserved' FOR UPDATE",x=>x.GetGuid(0),("sale",o.Id));
    }
    // Persist intent before any external refund. Completion attests ALL approved channel effects;
    // an unknown outcome stays Pending and blocks preparation/count. No automatic provider payout.
    public Task<MutationOutcome> BeginMixedRefundAsync(BranchScope scope,SalesRequest r,MixedRefund c,CancellationToken ct=default)=>Run(scope,r,"mixed-reversal-intent",c.Reversal?.SaleId??Guid.Empty,c,async(w,s,t)=>{
        var command=NormalizeRefund(c.Reversal);var sh=await Own(s,c.Custody);await NoPending(s,sh.Id);var o=await OrderBy(s,command.SaleId);
        await ValidateRefund(s,sh,o,command);await MixedApproval(s,command);
        foreach(var line in command.Lines)await PreflightReversal(s,sh,line.OriginalJournalId,line.AmountCentavos);
        Must(r.SourceId!=command.SourceId&&r.SourceId!=command.ApprovalId&&command.Lines.All(x=>x.EvidenceId!=r.SourceId),"Distinct intent source required");
        var cash=command.Lines.Where(x=>x.CashExchangeId.HasValue).Sum(x=>x.AmountCentavos);
        if(cash>0)
        {
            Must(await Expected(s,sh)>=cash,"Insufficient original drawer");
            await Intent(s,sh,o,command.Lines.First(x=>x.CashExchangeId.HasValue).CashExchangeId!.Value,"Refund",0,cash,cash);
        }
        await s.Change("INSERT INTO sales_mixed_intent(branch_id,approval_id,sale_id,shift_id,custody_epoch,actor_id,terminal_id,command_json,state,created_at) VALUES(@b,@approval,@sale,@shift,@epoch,@actor,@terminal,@command,'Pending',now())",("approval",command.ApprovalId),("sale",o.Id),("shift",sh.Id),("epoch",sh.Epoch),("actor",s.Actor),("terminal",sh.Terminal),("command",JsonSerializer.Serialize(command,Json)));
        await Bump(s,sh,"Open");
        return new MixedRefundView(o.Id,o.Version,checked(sh.Version+1),command.ApprovalId,"Pending",cash,checked(command.Lines.Sum(x=>x.AmountCentavos)-cash));
    },ct);
    public Task<MutationOutcome> CompleteMixedRefundAsync(BranchScope scope,SalesRequest r,MixedRefund c,CancellationToken ct=default)=>Run(scope,r,"mixed-reversal-complete",c.Reversal?.SaleId??Guid.Empty,c,async(w,s,t)=>{
        var command=NormalizeRefund(c.Reversal);var sh=await Own(s,c.Custody);var o=await OrderBy(s,command.SaleId);
        var pending=await s.One("SELECT shift_id,sale_id,custody_epoch,actor_id,terminal_id,command_json,state FROM sales_mixed_intent WHERE branch_id=@b AND approval_id=@approval FOR UPDATE",x=>new MixedIntent(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetGuid(3),x.GetGuid(4),x.GetString(5),x.GetString(6)),("approval",command.ApprovalId));
        Must(pending.State=="Pending"&&pending.Shift==sh.Id&&pending.Sale==o.Id&&pending.Epoch==sh.Epoch&&pending.Actor==s.Actor&&pending.Terminal==sh.Terminal&&pending.Command==JsonSerializer.Serialize(command,Json),"Exact original refund intent required");
        Must(r.SourceId!=command.SourceId&&r.SourceId!=command.ApprovalId&&command.Lines.All(x=>x.EvidenceId!=r.SourceId),"Distinct release source required");
        await ValidateRefund(s,sh,o,command);var manager=await MixedApproval(s,command);
        var cash=command.Lines.Where(x=>x.CashExchangeId.HasValue).Sum(x=>x.AmountCentavos);
        if(cash>0)
        {
            var e=await ExchangeBy(s,sh,o,command.Lines.First(x=>x.CashExchangeId.HasValue).CashExchangeId!.Value,"Refund");
            Must(e.Applied==cash&&e.Change==cash&&e.Received==0&&await Expected(s,sh)>=cash,"Refund custody mismatch");
            await Move(s,sh,e.Id,"Refund",cash,-1,command.Reason);await Applied(s,e);
        }
        foreach(var line in command.Lines)
        {
            await s.Change("INSERT INTO sales_tender_reversal_evidence(branch_id,evidence_id,approval_id,sale_id,tender_id,original_journal_id,kind,amount_centavos,cash_exchange_id,external_reference,actor_id,created_at) VALUES(@b,@id,@approval,@sale,@tender,@journal,@kind,@amount,@exchange,NULLIF(@reference,''),@actor,now())",("id",line.EvidenceId),("approval",command.ApprovalId),("sale",o.Id),("tender",line.TenderId),("journal",line.OriginalJournalId),("kind",line.CashExchangeId.HasValue?"Cash":"ManualClearing"),("amount",line.AmountCentavos),("exchange",line.CashExchangeId),("reference",line.ExternalReference??""),("actor",s.Actor));
        }
        var result=await finance.ReverseMixedAsync(w,command,t);
        Must(result.CashCentavos==cash&&result.ClearingCentavos==checked(command.Lines.Sum(x=>x.AmountCentavos)-cash)&&result.JournalIds.Count==command.Lines.Count,"ERP reversal mismatch");
        if(await HasStockReservation(s,o.Id))await erp.ReleaseAsync(w,new FinishReservation(r.SourceId,o.Id,sh.Day),t);
        foreach(var line in command.Lines)
            await s.Change("INSERT INTO sales_reversal(branch_id,reversal_id,original_tender_id,amount_centavos,actor_id,approved_by,approval_id,reason) VALUES(@b,@id,@tender,@amount,@actor,@manager,@approval,@reason)",("id",command.SourceId),("tender",line.TenderId),("amount",line.AmountCentavos),("actor",s.Actor),("manager",manager),("approval",command.ApprovalId),("reason",command.Reason));
        await Bump(s,o,"Voided");await CancelDeliveryOnVoid(s,o);
        await s.Change("UPDATE sales_mixed_intent SET state='Applied',completed_at=now() WHERE branch_id=@b AND approval_id=@approval AND state='Pending'",("approval",command.ApprovalId));
        await Bump(s,sh,"Open");
        await w.AppendEventAsync("sales.ticket-cancelled",JsonSerializer.Serialize(new{saleId=o.Id},Json),t);
        return new MixedRefundView(o.Id,checked(o.Version+1),checked(sh.Version+1),command.ApprovalId,"Applied",cash,result.ClearingCentavos,result.JournalIds);
    },ct);

    // Recovery review records evidence, never authorizes another payout or replaces finance approval.
    // A real effect with expired/revoked authority needs ERP-owned reconciliation. Remain Pending.
    public Task<MutationOutcome> ReviewPhysicalRecoveryAsync(BranchScope scope,SalesRequest r,ReviewPhysicalRecovery c,CancellationToken ct=default)=>Run(scope,r,"physical-recovery-review",c.ShiftId,c,async(w,s,t)=>{
        var sh=await ShiftBy(s,c.ShiftId);
        Must(sh.State=="Open"&&sh.Version==c.ShiftVersion&&sh.Cashier!=s.Actor,"Independent current custody review required");
        Id(c.IntentId);
        long expected;string digest;bool external=false;
        if(c.Kind=="Drawer")
        {
            var d=await DrawerOperationBy(s,c.IntentId);PendingDrawer(sh,d);
            expected=d.Amount;digest=Digest(d);
        }
        else if(c.Kind=="Exchange")
        {
            await NoMixedPending(s,sh.Id);
            var e=await ReadPending(s,c.IntentId);
            Must(e.Shift==sh.Id&&e.Epoch==sh.Epoch&&e.Actor==sh.Cashier&&e.Terminal==sh.Terminal,"Original exchange custody required");
            expected=e.Applied;digest=Digest(e);
        }
        else if(c.Kind=="Mixed")
        {
            var p=await s.One("SELECT shift_id,sale_id,custody_epoch,actor_id,terminal_id,command_json,state FROM sales_mixed_intent WHERE branch_id=@b AND approval_id=@id FOR UPDATE",x=>new MixedIntent(x.GetGuid(0),x.GetGuid(1),x.GetInt64(2),x.GetGuid(3),x.GetGuid(4),x.GetString(5),x.GetString(6)),("id",c.IntentId));
            Must(p.State=="Pending"&&p.Shift==sh.Id&&p.Epoch==sh.Epoch&&p.Actor==sh.Cashier&&p.Terminal==sh.Terminal,"Original mixed custody required");
            var command=NormalizeRefund(JsonSerializer.Deserialize<ReverseMixedTenders>(p.Command,Json));
            expected=command.Lines.Where(x=>x.CashExchangeId.HasValue).Sum(x=>x.AmountCentavos);
            external=command.Lines.Any(x=>!x.CashExchangeId.HasValue);digest=Digest(p);
        }
        else throw new ArgumentException("Unknown recovery intent kind");
        if(c.Observation is not ("Unknown" or "NoEffect" or "Applied" or "Discrepancy"))throw new ArgumentException("Unknown physical observation");
        Must(c.ObservedCashCentavos is null or >=0,"Negative observed cash");
        if(c.Observation=="Unknown")Must(c.ObservedCashCentavos is null,"Unknown outcome cannot assert cash");
        if(c.Observation=="NoEffect")Must(c.ObservedCashCentavos==0,"No-effect observation requires zero net cash");
        if(c.Observation=="Applied")Must(c.ObservedCashCentavos==expected,"Observed cash must match original intent");
        var evidence=Bounded(c.EvidenceReference,160);var reason=Reason(c.Reason);
        w.AppendAudit("sales.physical-recovery-evidence",c.IntentId.ToString("D"),JsonSerializer.Serialize(new{c.Kind,c.Observation,c.ObservedCashCentavos,expected,external,evidence,reason,digest,sh.Id,sh.Epoch,sh.Version},Json),r.SourceId.ToString("D"));
        return new PhysicalRecoveryView(c.IntentId,"Pending",c.Observation);
    },ct);

}
