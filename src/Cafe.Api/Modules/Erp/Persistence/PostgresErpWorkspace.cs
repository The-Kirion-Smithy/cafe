using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

public sealed partial class PostgresErpTransactions
{
    private static void Scope(PlatformWork w,string action)
    {
        if(w.Scope.Feature!="erp" || w.Scope.Action!=action) throw new UnauthorizedAccessException();
    }
    private static string Label(string value)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>160) throw new ArgumentException("Name must contain 1–160 characters");
        return value.Trim();
    }
    private static (string,object?)[] Page(int limit,int offset)
    {
        if(limit is <1 or >100 || offset<0) throw new ArgumentOutOfRangeException(nameof(limit));
        return new[]{("limit",(object?)limit),("offset",(object?)offset)};
    }
    private static Guid? NullableGuid(DbDataReader r,int n)=>r.IsDBNull(n)?null:r.GetGuid(n);
    private static DateOnly Day(DbDataReader r,int n)=>DateOnly.FromDateTime(r.GetDateTime(n));
    private static PartyRow Party(DbDataReader r)=>new(r.GetGuid(0),r.GetString(1),r.GetBoolean(2),r.GetBoolean(3),r.GetBoolean(4));
    private static JournalRow JournalRowFrom(DbDataReader r)=>new(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),Day(r,4),NullableGuid(r,5),r.GetGuid(6));
    private const string JournalFields="journal_id,source_event_id,subject_id,posting_type,business_date,reversal_of,actor";

    public Task<List<StockRow>> StockAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"stock_read");
        return new Sql(w,ct).Read("SELECT location_id,item_id,quantity,reserved,allocated,value_centavos,version FROM erp_stock_balance WHERE branch_id=@branch ORDER BY location_id,item_id LIMIT @limit OFFSET @offset",
            r=>new StockRow(r.GetGuid(0),r.GetGuid(1),r.GetDecimal(2),r.GetDecimal(3),r.GetDecimal(4),r.GetInt64(5),r.GetInt64(6)),Page(limit,offset));
    }
    public Task<List<PartyRow>> PartiesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"party_read");
        return new Sql(w,ct).Read("SELECT party_id,name,supplier,customer,active FROM erp_party WHERE branch_id=@branch ORDER BY name,party_id LIMIT @limit OFFSET @offset",Party,Page(limit,offset));
    }
    public async Task<List<CatalogRow>> CatalogAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"catalog_read");
        var s=new Sql(w,ct);
        var rows=await CatalogAvailability(s,limit,offset,false);
        var costs=await s.Access.RequireAsync(w.Scope.SessionId,w.Scope.BranchId,"erp","stock_read",ct) is not null;
        for(var i=0;i<rows.Count;i++)rows[i]=await CatalogConfiguration(s,rows[i],costs);
        return rows;
    }
    public Task<List<PurchaseRequestRow>> RequestsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"procurement_read");
        return new Sql(w,ct).Read("SELECT request_id,supplier_id,location_id,item_id,quantity,ceiling_centavos,state,version,requested_by,approved_by FROM erp_purchase_request WHERE branch_id=@branch ORDER BY created_at DESC,request_id LIMIT @limit OFFSET @offset",
            r=>new PurchaseRequestRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetGuid(3),r.GetDecimal(4),r.GetInt64(5),r.GetString(6),r.GetInt64(7),r.GetGuid(8),NullableGuid(r,9)),Page(limit,offset));
    }
    public Task<List<PurchaseOrderRow>> OrdersAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"procurement_read");
        return new Sql(w,ct).Read("SELECT order_id,request_id,supplier_id,location_id,item_id,ordered_qty,total_centavos,received_qty,received_centavos,version FROM erp_purchase_order WHERE branch_id=@branch ORDER BY created_at DESC,order_id LIMIT @limit OFFSET @offset",
            r=>new PurchaseOrderRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetGuid(3),r.GetGuid(4),r.GetDecimal(5),r.GetInt64(6),r.GetDecimal(7),r.GetInt64(8),r.GetInt64(9)),Page(limit,offset));
    }
    public Task<List<ReceivingReportRow>> ReceiptsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"procurement_read");
        return new Sql(w,ct).Read("SELECT receipt_id,order_id,supplier_id,quantity,cost_centavos,movement_id,business_date FROM erp_receiving_report WHERE branch_id=@branch ORDER BY created_at DESC,receipt_id LIMIT @limit OFFSET @offset",
            r=>new ReceivingReportRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetDecimal(3),r.GetInt64(4),r.GetGuid(5),Day(r,6)),Page(limit,offset));
    }
    public Task<List<SupplierInvoiceRow>> InvoicesAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"finance_read");
        return new Sql(w,ct).Read("SELECT i.invoice_id,i.receipt_id,i.supplier_id,i.normalized_reference,d.principal_centavos,d.outstanding_centavos,d.version,d.journal_id,d.business_date FROM erp_supplier_invoice i JOIN erp_open_document d ON d.branch_id=i.branch_id AND d.document_id=i.invoice_id WHERE i.branch_id=@branch ORDER BY d.created_at DESC,i.invoice_id LIMIT @limit OFFSET @offset",
            r=>new SupplierInvoiceRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetGuid(7),Day(r,8)),Page(limit,offset));
    }
    public Task<List<AccountRow>> AccountsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"journal_read");
        return new Sql(w,ct).Read("SELECT account_id,code,classification,control_mapping,active FROM erp_account WHERE branch_id=@branch ORDER BY code,account_id LIMIT @limit OFFSET @offset",
            r=>new AccountRow(r.GetGuid(0),r.GetString(1),r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.GetBoolean(4)),Page(limit,offset));
    }
    public Task<List<OpenDocumentRow>> DocumentsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"finance_read");
        return new Sql(w,ct).Read("SELECT document_id,party_id,kind,principal_centavos,outstanding_centavos,version,journal_id,business_date FROM erp_open_document WHERE branch_id=@branch ORDER BY created_at DESC,document_id LIMIT @limit OFFSET @offset",
            r=>new OpenDocumentRow(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetGuid(6),Day(r,7)),Page(limit,offset));
    }
    public Task<List<AllocationRow>> AllocationsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"finance_read");
        return new Sql(w,ct).Read("SELECT allocation_id,document_id,party_id,kind,amount_centavos,journal_id,actual_paid_date,recorded_at,actor FROM erp_settlement_allocation WHERE branch_id=@branch ORDER BY recorded_at DESC,allocation_id LIMIT @limit OFFSET @offset",
            r=>new AllocationRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetString(3),r.GetInt64(4),r.GetGuid(5),Day(r,6))
                {RecordedAt=new DateTimeOffset(r.GetDateTime(7),TimeSpan.Zero),ActorId=r.GetGuid(8)},Page(limit,offset));
    }
    public Task<List<JournalRow>> JournalsAsync(PlatformWork w,int limit,int offset,CancellationToken ct)
    {
        Scope(w,"journal_read");
        return new Sql(w,ct).Read("SELECT "+JournalFields+" FROM erp_journal WHERE branch_id=@branch ORDER BY created_at DESC,journal_id LIMIT @limit OFFSET @offset",JournalRowFrom,Page(limit,offset));
    }
    public async Task<JournalDetail> JournalDetailAsync(PlatformWork w,Guid id,CancellationToken ct)
    {
        Scope(w,"journal_read");Required(id);
        var s=new Sql(w,ct);
        var header=await s.One("SELECT "+JournalFields+" FROM erp_journal WHERE branch_id=@branch AND journal_id=@id",JournalRowFrom,("id",id));
        return new(header,await Lines(s,id));
    }
    public Task<List<MovementRow>> MovementsAsync(PlatformWork w,int limit,int offset,CancellationToken ct,string? direction=null)
    {
        Scope(w,"stock_read");
        var filter=direction switch{
            null or ""=>"",
            "inbound"=>" AND quantity_delta>0",
            "outbound"=>" AND quantity_delta<0",
            _=>throw new ArgumentException("Invalid movement direction filter")
        };
        return new Sql(w,ct).Read($"SELECT movement_id,location_id,item_id,event_source,subject_id,effect_kind,quantity_delta,reserved_delta,value_delta_centavos,resulting_version,journal_id,reason FROM erp_stock_movement WHERE branch_id=@branch{filter} ORDER BY occurred_at DESC,movement_id LIMIT @limit OFFSET @offset",
            r=>new MovementRow(r.GetGuid(0),r.GetGuid(1),r.GetGuid(2),r.GetGuid(3),r.GetGuid(4),r.GetString(5),r.GetDecimal(6),r.GetDecimal(7),r.GetInt64(8),r.GetInt64(9),NullableGuid(r,10),r.GetString(11)),Page(limit,offset));
    }
    public Task<ErpResult> CreateStockKeyAsync(PlatformWork w,CreateStockKey c,CancellationToken ct)
    {
        Scope(w,"stock_setup");Key(c.Key);
        return Execute(w,"proc_stock_setup",c.SourceId,c,async s=>{
            await ActiveKey(s,c.Key);
            await s.Changed("INSERT INTO erp_stock_balance(branch_id,location_id,item_id,quantity,reserved,allocated,value_centavos,version) VALUES(@branch,@location,@item,0,0,0,0,0)",
                ("location",c.Key.LocationId),("item",c.Key.ItemId));
            return Document();
        },ct);
    }
    public Task<ErpResult> SavePartyAsync(PlatformWork w,SaveParty c,CancellationToken ct)
    {
        Scope(w,"party_write");Required(c.PartyId);
        if(!c.Supplier&&!c.Customer) throw new ArgumentException("Party must be supplier or customer");
        c=c with {Name=Label(c.Name)};
        return Execute(w,"proc_party_save",c.SourceId,c,async s=>{
            if(c.Expected is null)
                await s.Changed("INSERT INTO erp_party(branch_id,party_id,name,supplier,customer,active) VALUES(@branch,@id,@name,@supplier,@customer,@active)",
                    ("id",c.PartyId),("name",c.Name),("supplier",c.Supplier),("customer",c.Customer),("active",c.Active));
            else
            {
                var prior=await s.One("SELECT party_id,name,supplier,customer,active FROM erp_party WHERE branch_id=@branch AND party_id=@id FOR UPDATE",Party,("id",c.PartyId));
                if(prior!=c.Expected) throw new InvalidOperationException("Party changed; refresh before editing");
                // Never remove existing party roles; outstanding documents remain collectible after deactivation.
                if((prior.Supplier&&!c.Supplier)||(prior.Customer&&!c.Customer)) throw new InvalidOperationException("Existing party role cannot be removed");
                await s.Changed("UPDATE erp_party SET name=@name,supplier=@supplier,customer=@customer,active=@active WHERE branch_id=@branch AND party_id=@id",
                    ("id",c.PartyId),("name",c.Name),("supplier",c.Supplier),("customer",c.Customer),("active",c.Active));
            }
            return Document();
        },ct);
    }
    public Task<ErpResult> SaveCatalogAsync(PlatformWork w,SaveCatalogVariant c,CancellationToken ct)
    {
        Scope(w,"catalog_write");Required(c.VariantId);Required(c.RevisionId);Key(c.Key);
        if(c.UnitCentavos<=0 || c.RevisionId!=c.SourceId || c.ExpectedRevisionId==c.RevisionId) throw new ArgumentException("Positive price and new source-bound revision required");
        c=c with {Description=Label(c.Description),UnitsPerItem=Quantity(c.UnitsPerItem)};
        return Execute(w,"proc_catalog_save",c.SourceId,c,async s=>{
            if(c.Enabled)await ActiveKey(s,c.Key);
            await Load(s,c.Key);
            if(!await s.One("SELECT NOT EXISTS(SELECT 1 FROM sales_catalog WHERE branch_id=@branch AND revision_id=@revision)",r=>r.GetBoolean(0),("revision",c.RevisionId))) throw new InvalidOperationException("Revision already assigned");
            if(c.ExpectedRevisionId is null)
                await s.Changed("INSERT INTO sales_catalog(branch_id,variant_id,revision_id,description,unit_centavos,location_id,item_id,units_per_item,enabled) VALUES(@branch,@id,@revision,@name,@price,@location,@item,@units,@enabled)",
                    ("id",c.VariantId),("revision",c.RevisionId),("name",c.Description),("price",c.UnitCentavos),("location",c.Key.LocationId),("item",c.Key.ItemId),("units",c.UnitsPerItem),("enabled",c.Enabled));
            else
                await s.Changed("UPDATE sales_catalog SET revision_id=@revision,description=@name,unit_centavos=@price,location_id=@location,item_id=@item,units_per_item=@units,enabled=@enabled WHERE branch_id=@branch AND variant_id=@id AND revision_id=@expected",
                    ("id",c.VariantId),("revision",c.RevisionId),("name",c.Description),("price",c.UnitCentavos),("location",c.Key.LocationId),("item",c.Key.ItemId),("units",c.UnitsPerItem),("enabled",c.Enabled),("expected",c.ExpectedRevisionId));
            return Document();
        },ct);
    }
}
