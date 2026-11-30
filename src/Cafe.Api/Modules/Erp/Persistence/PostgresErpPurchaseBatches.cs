using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private sealed record BatchHeader(string Kind,Guid Supplier,Guid? Parent);
    private static void BatchIds(Guid source,Guid batch,IReadOnlyList<Guid> sources,IReadOnlyList<Guid> ids)
    {
        Required(source);Required(batch);
        if(sources.Count is <1 or >100||ids.Count!=sources.Count||sources.Any(x=>x==Guid.Empty||x==source)||
            ids.Any(x=>x==Guid.Empty||x==batch)||sources.Distinct().Count()!=sources.Count||ids.Distinct().Count()!=ids.Count)
            throw new ArgumentException("1–100 distinct line identities and sources required");
    }
    private static async Task<BatchHeader> LoadBatch(Sql s,Guid id,string kind)
    {
        Required(id);
        var b=await s.One("SELECT kind,supplier_id,parent_id FROM erp_procurement_batch WHERE branch_id=@branch AND batch_id=@id FOR UPDATE",
            r=>new BatchHeader(r.GetString(0),r.GetGuid(1),NullableGuid(r,2)),("id",id));
        if(b.Kind!=kind)throw new InvalidOperationException("Wrong procurement batch kind");
        return b;
    }
    private static Task<List<Guid>> BatchLines(Sql s,Guid id)=>s.Read(
        "SELECT line_id FROM erp_procurement_batch_line WHERE branch_id=@branch AND batch_id=@id ORDER BY ordinal",
        r=>r.GetGuid(0),("id",id));
    private static void MatchBatchLines(IReadOnlyList<Guid> allowed,IReadOnlyList<Guid> submitted,bool complete)
    {
        if(submitted.Distinct().Count()!=submitted.Count||submitted.Any(x=>!allowed.Contains(x))||(complete&&allowed.Count!=submitted.Count))
            throw new InvalidOperationException("Batch line set mismatch");
    }
    private static async Task AddBatch(Sql s,Guid id,string kind,Guid? parent,Guid source,Guid supplier,IReadOnlyList<Guid> lines)
    {
        await s.Changed("INSERT INTO erp_procurement_batch(branch_id,batch_id,kind,parent_id,source_id,supplier_id,actor,created_at) VALUES(@branch,@id,@kind,@parent,@source,@supplier,@actor,now())",
            ("id",id),("kind",kind),("parent",parent),("source",source),("supplier",supplier),("actor",s.Actor));
        for(int i=0;i<lines.Count;i++)
            await s.Changed("INSERT INTO erp_procurement_batch_line(branch_id,batch_id,line_id,ordinal) VALUES(@branch,@batch,@id,@ordinal)",
                ("batch",id),("id",lines[i]),("ordinal",i+1));
    }
    private static async Task FreshBatchSources(Sql s,IEnumerable<Guid> sources)
    {
        foreach(var source in sources)
            if(await s.One("SELECT EXISTS(SELECT 1 FROM erp_operation_receipt WHERE branch_id=@branch AND source_event_id=@source)",r=>r.GetBoolean(0),("source",source)))
                throw new InvalidOperationException("Batch line source already used; retry original parent command");
    }
    private static async Task RequireUngrouped(Sql s,Guid id,bool inBatch)
    {
        if(!inBatch&&await s.One("SELECT EXISTS(SELECT 1 FROM erp_procurement_batch_line WHERE branch_id=@branch AND line_id=@id)",r=>r.GetBoolean(0),("id",id)))
            throw new InvalidOperationException("Use parent procurement batch operation");
    }

    public Task<ErpResult> CreatePurchaseBatchAsync(PlatformWork w,CreatePurchaseBatch c,CancellationToken ct)
    {
        Scope(w,"purchase_request");Required(c.SupplierId);
        if(c.Lines is null||c.Lines.Any(x=>x is null))throw new ArgumentException("Purchase lines required");
        var lines=c.Lines.Select(x=>x with{Quantity=Quantity(x.Quantity)}).OrderBy(x=>x.RequestId).ToArray();
        BatchIds(c.SourceId,c.BatchId,lines.Select(x=>x.SourceId).ToArray(),lines.Select(x=>x.RequestId).ToArray());
        if(lines.Any(x=>x.SupplierId!=c.SupplierId)||lines.Select(x=>x.Key).Distinct().Count()!=lines.Length)
            throw new ArgumentException("One supplier and distinct stock keys required");
        c=c with{Lines=lines};
        return Execute(w,"proc_batch_request",c.SourceId,c,async s=>{
            await FreshBatchSources(s,lines.Select(x=>x.SourceId));
            foreach(var line in lines)await CreateRequestAsync(w,line,ct);
            await AddBatch(s,c.BatchId,"request",null,c.SourceId,c.SupplierId,lines.Select(x=>x.RequestId).ToArray());
            return Document();
        },ct);
    }
    public Task<ErpResult> ApprovePurchaseBatchAsync(PlatformWork w,ApprovePurchaseBatch c,CancellationToken ct)
    {
        Scope(w,"approve_purchase");
        if(c.Lines is null||c.Lines.Any(x=>x is null))throw new ArgumentException("Purchase lines required");
        var lines=c.Lines.OrderBy(x=>x.RequestId).ToArray();
        BatchIds(c.SourceId,c.BatchId,lines.Select(x=>x.SourceId).ToArray(),lines.Select(x=>x.RequestId).ToArray());
        c=c with{Lines=lines};
        return Execute(w,"proc_batch_approve",c.SourceId,c,async s=>{
            await FreshBatchSources(s,lines.Select(x=>x.SourceId));
            await LoadBatch(s,c.BatchId,"request");
            MatchBatchLines(await BatchLines(s,c.BatchId),lines.Select(x=>x.RequestId).ToArray(),true);
            foreach(var line in lines)await ApproveRequestCore(w,line,true,ct);
            return Document();
        },ct);
    }
    public Task<ErpResult> OrderPurchaseBatchAsync(PlatformWork w,OrderPurchaseBatch c,CancellationToken ct)
    {
        Scope(w,"purchase_order");Required(c.RequestBatchId);
        if(c.Lines is null||c.Lines.Any(x=>x is null))throw new ArgumentException("Purchase lines required");
        var lines=c.Lines.OrderBy(x=>x.RequestId).ToArray();
        BatchIds(c.SourceId,c.BatchId,lines.Select(x=>x.SourceId).ToArray(),lines.Select(x=>x.OrderId).ToArray());
        c=c with{Lines=lines};
        return Execute(w,"proc_batch_order",c.SourceId,c,async s=>{
            await FreshBatchSources(s,lines.Select(x=>x.SourceId));
            var b=await LoadBatch(s,c.RequestBatchId,"request");
            MatchBatchLines(await BatchLines(s,c.RequestBatchId),lines.Select(x=>x.RequestId).ToArray(),true);
            foreach(var line in lines)await CreateOrderCore(w,line,true,ct);
            await AddBatch(s,c.BatchId,"order",c.RequestBatchId,c.SourceId,b.Supplier,lines.Select(x=>x.OrderId).ToArray());
            return Document();
        },ct);
    }
    public Task<ErpResult> ReceivePurchaseBatchAsync(PlatformWork w,ReceivePurchaseBatch c,CancellationToken ct)
    {
        Scope(w,"purchase_receive");Required(c.OrderBatchId);
        if(c.Lines is null||c.Lines.Any(x=>x is null))throw new ArgumentException("Receipt lines required");
        var lines=c.Lines.Select(x=>x with{Quantity=Quantity(x.Quantity)}).OrderBy(x=>x.OrderId).ToArray();
        BatchIds(c.SourceId,c.BatchId,lines.Select(x=>x.SourceId).ToArray(),lines.Select(x=>x.ReceiptId).ToArray());
        if(lines.Select(x=>x.BusinessDate).Distinct().Count()!=1)throw new ArgumentException("One business date per receipt batch required");
        c=c with{Lines=lines};
        return Execute(w,"proc_batch_receipt",c.SourceId,c,async s=>{
            await FreshBatchSources(s,lines.Select(x=>x.SourceId));
            var b=await LoadBatch(s,c.OrderBatchId,"order");
            MatchBatchLines(await BatchLines(s,c.OrderBatchId),lines.Select(x=>x.OrderId).ToArray(),false);
            var effects=new List<StockEffect>();var journals=new List<Guid>();long cost=0;
            foreach(var line in lines)
            {
                var result=await ReceiveOrderCore(w,line,true,ct);
                effects.AddRange(result.Effects);cost=checked(cost+result.CostCentavos);
                if(result.JournalId is Guid journal)journals.Add(journal);
            }
            await AddBatch(s,c.BatchId,"receipt",c.OrderBatchId,c.SourceId,b.Supplier,lines.Select(x=>x.ReceiptId).ToArray());
            // Each receipt line owns its exact historical journal; never invent a header journal.
            return new(effects,null,cost){RelatedJournalIds=journals.AsReadOnly()};
        },ct);
    }
    public Task<List<PurchaseBatchRow>> PurchaseBatchesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"procurement_read");return new Sql(w,ct).Read("""
            SELECT b.batch_id,b.kind,b.parent_id,b.supplier_id,b.created_at,
                ARRAY(SELECT l.line_id FROM erp_procurement_batch_line l WHERE l.branch_id=b.branch_id AND l.batch_id=b.batch_id ORDER BY l.ordinal)
            FROM erp_procurement_batch b WHERE b.branch_id=@branch ORDER BY b.created_at DESC,b.batch_id LIMIT @limit OFFSET @offset
            """,r=>new PurchaseBatchRow(r.GetGuid(0),r.GetString(1),NullableGuid(r,2),r.GetGuid(3),new DateTimeOffset(r.GetDateTime(4),TimeSpan.Zero),r.GetFieldValue<Guid[]>(5)),Page(limit,offset));
    }
}
