#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using System.Security.Cryptography;
using System.Text;
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;
public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task Setup_drafts_branch_readiness_and_non_fiscal_order_tickets_enforce_audit_and_safety()
    {
        await using var f=await Fixture.Create();await NamedStock(f,true);
        await f.Run("""INSERT INTO branch_grants("Id","ActorId","BranchId","Feature","Action") VALUES(@g1,@actor,@b,'sales','orders.read'),(@g2,@actor,@b,'sales','kitchen.read') ON CONFLICT DO NOTHING""",("g1",Id()),("g2",Id()),("actor",f.Actor));
        // Persistent multi-step setup draft save, update, stale version refusal and invalid JSON refusal.
        await Assert.ThrowsAsync<ArgumentException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveSetupDraftAsync(w,new(Id(),"onboarding","step-1","not-json",null),t),"stock_setup"));
        await f.Tx("erp",(w,t)=>f.Service.SaveSetupDraftAsync(w,new(Id(),"onboarding","step-1","{\"cafeName\":\"Test\"}",null),t),"stock_setup");
        await f.Tx("erp",(w,t)=>f.Service.SaveSetupDraftAsync(w,new(Id(),"onboarding","step-2","{\"cafeName\":\"Test\",\"tax\":\"non-fiscal\"}",0),t),"stock_setup");
        await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Tx("erp",(w,t)=>f.Service.SaveSetupDraftAsync(w,new(Id(),"onboarding","step-3","{}",0),t),"stock_setup"));
        var draft=Assert.Single(await f.Tx("erp",(w,t)=>f.Service.SetupDraftsAsync(w,t),"stock_read"));
        Assert.Equal("step-2",draft.StepName);Assert.Equal(1L,draft.Version);
        // Real branch readiness reads persisted tables.
        var readiness=await f.Tx("erp",(w,t)=>f.Service.BranchReadinessAsync(w,t),"stock_read");
        Assert.Equal(9,readiness.Checks.Count);
        Assert.True(readiness.Checks.Single(x=>x.CheckKey=="locations").Ready);
        Assert.True(readiness.Checks.Single(x=>x.CheckKey=="items").Ready);
        Assert.False(readiness.Checks.Single(x=>x.CheckKey=="catalog").Ready);
        Assert.False(readiness.ConfigurationReady);

        // Non-fiscal order receipt & kitchen ticket rendering with HTML escaping, monotonic numbering, reprint flag, SHA-256 and price redaction on kitchen tickets.
        var saleId=Id();
        await f.Run("""INSERT INTO sales_order(branch_id,sale_id,shift_id,state,version,bill_snapshot,confirmed_at) VALUES(@b,@sale,@shift,'Confirmed',1,'{"description":"<script>Latte</script>","quantity":2,"total":25000,"lines":[{"description":"<script>Latte</script>","quantity":2,"totalCentavos":25000,"kitchenStation":"BAR"}]}'::jsonb,now())""",("sale",saleId),("shift",f.Shift));
        var p1=Id();var src1=Id();
        var rec1=await f.Tx("sales",(w,t)=>f.Service.RenderOrderDocumentAsync(w,new(src1,p1,saleId,"CustomerReceipt","Initial copy"),t),"orders.read");
        Assert.Equal(1L,rec1.SequenceNumber);Assert.False(rec1.IsReprint);
        var html1=Encoding.UTF8.GetString(Convert.FromBase64String(rec1.Base64));
        Assert.Equal(rec1.Sha256,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html1))));
        Assert.Contains("INTERNAL NON-FISCAL ACKNOWLEDGMENT",html1);
        Assert.Contains("&lt;script&gt;Latte&lt;/script&gt;",html1);
        Assert.DoesNotContain("<script>",html1);
        Assert.Contains("PHP 250.00",html1);
        // Exact source replay returns same receipt without incrementing sequence.
        var replay=await f.Tx("sales",(w,t)=>f.Service.RenderOrderDocumentAsync(w,new(src1,p1,saleId,"CustomerReceipt","Initial copy"),t),"orders.read");
        Assert.Equal(rec1.SequenceNumber,replay.SequenceNumber);Assert.Equal(rec1.Sha256,replay.Sha256);
        // Second print marks IsReprint=true and increments sequence to 2.
        var rec2=await f.Tx("sales",(w,t)=>f.Service.RenderOrderDocumentAsync(w,new(Id(),Id(),saleId,"CustomerReceipt","Customer requested copy"),t),"orders.read");
        Assert.Equal(2L,rec2.SequenceNumber);Assert.True(rec2.IsReprint);
        // Kitchen ticket uses separate sequence starting at 1, includes station [BAR], and omits pricing!
        var kt1=await f.Tx("sales",(w,t)=>f.Service.RenderOrderDocumentAsync(w,new(Id(),Id(),saleId,"KitchenTicket","Bar ticket"),t),"kitchen.read");
        Assert.Equal(1L,kt1.SequenceNumber);Assert.False(kt1.IsReprint);
        var ktHtml=Encoding.UTF8.GetString(Convert.FromBase64String(kt1.Base64));
        Assert.Contains("KITCHEN PREPARATION TICKET — NON-FISCAL",ktHtml);
        Assert.Contains("[BAR]",ktHtml);
        Assert.DoesNotContain("250.00",ktHtml);
        var history=await f.Tx("sales",(w,t)=>f.Service.OrderPrintHistoryAsync(w,saleId,50,0,t),"orders.read");
        Assert.Equal(3,history.Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Tx("erp",(w,t)=>f.Service.OrderPrintHistoryAsync(w,saleId,50,0,t),"stock_read"));
    }
}
#endif
