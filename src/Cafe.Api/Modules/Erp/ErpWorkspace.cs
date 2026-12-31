#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS) || CAFE_OPERATIONAL_STAGING
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Npgsql;

namespace Cafe.Api.Modules.Erp;

// W04 explicitly mounts this same named, branch-scoped workspace in the isolated
// qualification or operational staging profile. Ordinary ErpModule.Map remains empty.
// W04 owns HTTPS, cookie, CSRF, exact route/privilege manifests and host build gates.
public static class ErpWorkspace
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public sealed record Envelope<T>(string Key,T Command);
    private static Task<BranchScope?> Access(HttpContext http,IBranchAccess access,Guid branch,string action,CancellationToken ct,string feature="erp")=>
        Guid.TryParse(http.User.FindFirst("session_id")?.Value,out var session)
            ?access.RequireAsync(session,branch,feature,action,ct):Task.FromResult<BranchScope?>(null);
    private static string? SafeDetail(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var clean = string.Join(' ', message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (clean.Length == 0 || clean.Length > 180) return null;
        if (clean.Contains("SQLSTATE", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("SELECT ", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("INSERT ", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("UPDATE ", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("DELETE ", StringComparison.OrdinalIgnoreCase) ||
            clean.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            return null;
        return clean;
    }

    private static async Task<IResult> Safe(Func<Task<IResult>> action)
    {
        try{return await action();}
        catch(UnauthorizedAccessException){return Results.Forbid();}
        catch(ArgumentException ex){return Results.BadRequest(new{code="invalid_command",detail=SafeDetail(ex.Message)});}
        catch(MutationConflictException){return Results.Conflict(new{code="mutation_conflict"});}
        catch(InvalidOperationException ex){return Results.Conflict(new{code="state_conflict",detail=SafeDetail(ex.Message)});}
        catch(PostgresException e) when(e.SqlState is "40001" or "40P01" or "23505" or "23503" or "23514" or "P0001"){return Results.Conflict(new{code="transaction_conflict"});}
    }
    #if CAFE_QUALIFICATION_BUSINESS
    public static void MapQualification(RouteGroupBuilder e) => MapWorkspace(e);
    #endif
    #if CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS
    public static void MapOperational(RouteGroupBuilder e) => MapWorkspace(e);
    #endif
    private static void MapWorkspace(RouteGroupBuilder e)
    {
        e.RequireAuthorization();
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        MapExpenseRequests(e);
        e.MapGet("/financial-position",(Guid branchId,DateOnly asOf,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.FinancialPositionAsync(w,asOf,t),ct));
        }));
        e.MapGet("/financial-position.csv",(Guid branchId,DateOnly asOf,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            if(scope is null)return Results.Forbid();
            var content=await tx.ExecuteAsync(scope,(w,t)=>service.FinancialPositionCsvAsync(w,asOf,t),ct);
            http.Response.Headers.CacheControl="no-store";
            return Results.File(content,"text/csv; charset=utf-8",$"financial-position-{asOf:yyyyMMdd}.csv");
        }));
        e.MapGet("/income-statement",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.IncomeStatementAsync(w,from,through,t),ct));
        }));
        e.MapGet("/income-statement.csv",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            if(scope is null)return Results.Forbid();
            var content=await tx.ExecuteAsync(scope,(w,t)=>service.IncomeStatementCsvAsync(w,from,through,t),ct);
            http.Response.Headers.CacheControl="no-store";
            return Results.File(content,"text/csv; charset=utf-8",$"income-statement-{from:yyyyMMdd}-{through:yyyyMMdd}.csv");
        }));
        e.MapGet("/general-ledger",(Guid branchId,Guid accountId,DateOnly from,DateOnly through,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.GeneralLedgerAsync(w,accountId,from,through,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/general-ledger.csv",(Guid branchId,Guid accountId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            if(scope is null)return Results.Forbid();
            var content=await tx.ExecuteAsync(scope,(w,t)=>service.GeneralLedgerCsvAsync(w,accountId,from,through,t),ct);
            http.Response.Headers.CacheControl="no-store";
            return Results.File(content,"text/csv; charset=utf-8",$"general-ledger-{accountId:N}-{from:yyyyMMdd}-{through:yyyyMMdd}.csv");
        }));
        e.MapGet("/historical-profitability",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.HistoricalProfitabilityAsync(w,from,through,t),ct));
        }));
        static IResult DigitalFile(HttpContext http,byte[] bytes,string format,string baseName)
        {
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers["X-Content-Type-Options"]="nosniff";
            var mime=format=="pdf"?"application/pdf":"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
            return Results.File(bytes,mime,$"{baseName}.{format}");
        }
        foreach(var fmt in new[]{"pdf","xlsx"})
        {
            var format=fmt;
            e.MapGet($"/trial-balance.{format}",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"journal_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.TrialBalanceDigitalExportAsync(w,from,through,format,t),ct);
                return DigitalFile(http,bytes,format,$"trial-balance-{from:yyyyMMdd}-{through:yyyyMMdd}");
            }));
            e.MapGet($"/financial-position.{format}",(Guid branchId,DateOnly asOf,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"journal_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.FinancialPositionDigitalExportAsync(w,asOf,format,t),ct);
                return DigitalFile(http,bytes,format,$"financial-position-{asOf:yyyyMMdd}");
            }));
            e.MapGet($"/income-statement.{format}",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"journal_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.IncomeStatementDigitalExportAsync(w,from,through,format,t),ct);
                return DigitalFile(http,bytes,format,$"income-statement-{from:yyyyMMdd}-{through:yyyyMMdd}");
            }));
            e.MapGet($"/general-ledger.{format}",(Guid branchId,Guid accountId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"journal_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.GeneralLedgerDigitalExportAsync(w,accountId,from,through,format,t),ct);
                return DigitalFile(http,bytes,format,$"general-ledger-{accountId:N}-{from:yyyyMMdd}-{through:yyyyMMdd}");
            }));
            e.MapGet($"/historical-profitability.{format}",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"stock_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.HistoricalProfitabilityDigitalExportAsync(w,from,through,format,t),ct);
                return DigitalFile(http,bytes,format,$"historical-profitability-{from:yyyyMMdd}-{through:yyyyMMdd}");
            }));
            e.MapGet($"/aging.{format}",(Guid branchId,string kind,DateOnly asOf,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"finance_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.AgingDigitalExportAsync(w,kind,asOf,format,t),ct);
                return DigitalFile(http,bytes,format,$"aging-{kind.ToLowerInvariant()}-{asOf:yyyyMMdd}");
            }));
            e.MapGet($"/party-statement.{format}",(Guid branchId,Guid partyId,string kind,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
                var scope=await Access(http,access,branchId,"finance_read",ct);
                if(scope is null)return Results.Forbid();
                var bytes=await tx.ExecuteAsync(scope,(w,t)=>service.PartyStatementDigitalExportAsync(w,partyId,kind,from,through,format,t),ct);
                return DigitalFile(http,bytes,format,$"party-statement-{kind.ToLowerInvariant()}-{partyId:N}-{from:yyyyMMdd}-{through:yyyyMMdd}");
            }));
        }
        e.MapGet("/booking-conversions",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.BookingConversionsAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/booking-convert",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ConvertBooking> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command?.Custody is null)return Results.BadRequest();
            var terminal=body.Command.Custody.TerminalId;
            if(terminal==Guid.Empty||await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct)!=terminal)return Results.Forbid();
            var result=await service.ConvertBookingAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/booking-deposits",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.BookingDepositsAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/booking-deposit-record",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RecordBookingDeposit> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking-reserve",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.RecordBookingDepositAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/booking-deposit-apply",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ApplyBookingDeposit> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.ApplyBookingDepositAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/booking-deposit-refund",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RefundBookingDeposit> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve_finance",ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.RefundBookingDepositAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/menu-label/{variantId:guid}",(Guid branchId,Guid variantId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ReadMenuLabelAsync(w,variantId,t),ct));
        }));
        e.MapGet("/menu-labels",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.MenuLabelsAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/menu-label",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.PublishMenuLabel> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_write",ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.PublishMenuLabelAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/channel-policies",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_read",ct)??await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ChannelPoliciesAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/channel-policy",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.PublishChannelPolicy> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_write",ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.PublishChannelPolicyAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/order-drafts",(Guid branchId,string? state,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.OrderDraftsAsync(w,state,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/order-draft-park",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ParkOrderDraft> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.ParkOrderDraftAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/order-draft-close",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.CloseOrderDraft> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.CloseOrderDraftAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/kitchen-stations",(Guid branchId,string? station,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"kitchen.read",ct,"sales")??await Access(http,access,branchId,"report.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.KitchenStationQueueAsync(w,station,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/modifier-configuration/{variantId:guid}",(Guid branchId,Guid variantId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ReadModifierConfigurationAsync(w,variantId,t),ct));
        }));
        e.MapGet("/modifier-choices/{variantId:guid}",(Guid branchId,Guid variantId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ReadModifierChoicesAsync(w,variantId,t),ct));
        }));
        e.MapPost("/menu-modifiers",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.PublishModifiers> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_write",ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.PublishModifiersAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        Read<ReplenishmentRow>(e,"replenishment","stock_read",(s,w,n,o,t)=>s.ReplenishmentAsync(w,n,o,t));
        Write<SaveReplenishment>(e,"replenishment-policy","stock_setup",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveReplenishmentAsync(w,c,t));
        Read<DisbursementRow>(e,"disbursements","finance_read",(s,w,n,o,t)=>s.DisbursementsAsync(w,n,o,t));
        Write<RequestDisbursement>(e,"disbursement-request","settle_document",c=>c.SourceId,c=>c.VoucherId,(s,w,c,t)=>s.RequestDisbursementAsync(w,c,t));
        Write<DecideDisbursement>(e,"disbursement-decision","approve_finance",c=>c.SourceId,c=>c.VoucherId,(s,w,c,t)=>s.DecideDisbursementAsync(w,c,t));
        Write<RecordDisbursement>(e,"disbursement-record","settle_document",c=>c.SourceId,c=>c.VoucherId,(s,w,c,t)=>s.RecordDisbursementAsync(w,c,t));
        e.MapGet("/booking-stock",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.BookingStockAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/booking-stock",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.CommitBookingStock> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking-reserve",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.CommitBookingStockAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/release-booking-stock",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ReleaseBookingStock> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking-revise",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.ReleaseBookingStockAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/trial-balance.csv",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            if(scope is null)return Results.Forbid();
            var content=await tx.ExecuteAsync(scope,(w,t)=>service.TrialBalanceCsvAsync(w,from,through,t),ct);
            http.Response.Headers.CacheControl="no-store";
            return Results.File(content,"text/csv; charset=utf-8",$"trial-balance-{from:yyyyMMdd}-{through:yyyyMMdd}.csv");
        }));
        e.MapGet("/historical-sale-costs",(Guid branchId,DateOnly from,DateOnly through,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.HistoricalSaleCostsAsync(w,from,through,limit??50,offset??0,t),ct));
        }));
        Read<PurchasingUnitRow>(e,"purchasing-units","stock_read",(s,w,n,o,t)=>s.PurchasingUnitsAsync(w,n,o,t));
        Read<PurchasingUnitUse>(e,"purchasing-unit-history","procurement_read",(s,w,n,o,t)=>s.PurchasingUnitUsesAsync(w,n,o,t));
        Write<PublishPurchasingUnit>(e,"purchasing-unit","stock_setup",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.PublishPurchasingUnitAsync(w,c,t));
        Write<RetirePurchasingUnit>(e,"retire-purchasing-unit","stock_setup",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.RetirePurchasingUnitAsync(w,c,t));
        e.MapGet("/stock-lots",(Guid branchId,DateOnly asOf,int? expiringWithinDays,bool? includeDepleted,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.StockLotsAsync(w,asOf,expiringWithinDays??7,includeDepleted??false,limit??50,offset??0,t),ct));
        }));
        Write<RecordStockLot>(e,"stock-lot","stock_manage",c=>c.SourceId,c=>c.LotId,(s,w,c,t)=>s.RecordStockLotAsync(w,c,t));
        Write<RecordLotDepletion>(e,"stock-lot-depletion","stock_manage",c=>c.SourceId,c=>c.DepletionId,(s,w,c,t)=>s.RecordLotDepletionAsync(w,c,t));
        e.MapGet("/aging",(Guid branchId,string kind,DateOnly asOf,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.AgingReportAsync(w,kind,asOf,limit??50,offset??0,t),ct));
        }));
        Write<SetDocumentDueDate>(e,"document-due-date","settle_document",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SetDocumentDueDateAsync(w,c,t));
        Read<TreasuryMethodRow>(e,"treasury-methods","finance_read",(s,w,n,o,t)=>s.TreasuryMethodsAsync(w,n,o,t));
        Write<SaveTreasuryMethod>(e,"treasury-method","approve_finance",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveTreasuryMethodAsync(w,c,t));
        e.MapGet("/merchant-settlement-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.MerchantSettlementPoliciesAsync(w,t),ct));
        }));
        Write<SaveMerchantSettlementPolicy>(e,"merchant-settlement-policy","approve_finance",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveMerchantSettlementPolicyAsync(w,c,t));
        e.MapGet("/merchant-clearing-queue",(Guid branchId,string? channel,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.UnsettledClearingTendersAsync(w,channel,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/merchant-settlement-batches",(Guid branchId,string? state,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.MerchantSettlementBatchesAsync(w,state,limit??50,offset??0,t),ct));
        }));
        Write<PrepareMerchantSettlement>(e,"merchant-settlement-prepare","settle_document",c=>c.SourceId,c=>c.BatchId,(s,w,c,t)=>s.PrepareMerchantSettlementAsync(w,c,t));
        Write<DecideMerchantSettlement>(e,"merchant-settlement-decide","approve_finance",c=>c.SourceId,c=>c.BatchId,(s,w,c,t)=>s.DecideMerchantSettlementAsync(w,c,t));
        e.MapGet("/historical-refund-candidates",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.HistoricalRefundCandidatesAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/historical-refunds",(Guid branchId,Guid? saleId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.HistoricalRefundsAsync(w,saleId,limit??50,offset??0,t),ct));
        }));
        Write<RequestHistoricalRefund>(e,"historical-refund-request","settle_document",c=>c.SourceId,c=>c.RefundId,(s,w,c,t)=>s.RequestHistoricalRefundAsync(w,c,t));
        Write<DecideHistoricalRefund>(e,"historical-refund-decide","approve_finance",c=>c.SourceId,c=>c.RefundId,(s,w,c,t)=>s.DecideHistoricalRefundAsync(w,c,t));
        e.MapGet("/return-recoveries",(Guid branchId,Guid? saleId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ReturnRecoveriesAsync(w,saleId,limit??50,offset??0,t),ct));
        }));
        Write<ApproveReturnRecovery>(e,"approve-return-recovery","approve_finance",c=>c.SourceId,c=>c.Command?.RecoveryId??Guid.Empty,(s,w,c,t)=>s.ApproveReturnRecoveryAsync(w,c,t));
        Write<RecordReturnRecovery>(e,"return-recovery","stock_manage",c=>c.SourceId,c=>c.RecoveryId,(s,w,c,t)=>s.RecordReturnRecoveryAsync(w,c,t));
        e.MapGet("/setup-readiness",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.BranchReadinessAsync(w,t),ct));
        }));
        e.MapGet("/setup-drafts",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.SetupDraftsAsync(w,t),ct));
        }));
        Write<SaveSetupDraft>(e,"setup-draft","stock_setup",c=>c.SourceId,c=>c.SourceId,(s,w,c,t)=>s.SaveSetupDraftAsync(w,c,t));
        e.MapGet("/order-prints",(Guid branchId,Guid? saleId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"orders.read",ct,"sales")??await Access(http,access,branchId,"kitchen.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.OrderPrintHistoryAsync(w,saleId,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/order-document-render",(Guid branchId,Envelope<RenderOrderDocument> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"orders.read",ct,"sales")??await Access(http,access,branchId,"kitchen.read",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await tx.ExecuteAsync(scope,(w,t)=>service.RenderOrderDocumentAsync(w,body.Command,t),ct);
            return Results.Ok(new{result,replayed=false});
        }));
        e.MapGet("/variant-strategies",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_read",ct)??await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.VariantStrategiesAsync(w,limit??50,offset??0,t),ct));
        }));
        Write<PublishVariantStrategy>(e,"variant-strategy","catalog_write",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.PublishVariantStrategyAsync(w,c,t));
        e.MapGet("/branch-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct)??await Access(http,access,branchId,"procurement_read",ct)??await Access(http,access,branchId,"shift.read",ct,"sales")??await Access(http,access,branchId,"kitchen.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.BranchPoliciesAsync(w,t),ct));
        }));
        e.MapGet("/branch-policy-history",(Guid branchId,string? policyKey,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.BranchPolicyHistoryAsync(w,policyKey,limit??50,offset??0,t),ct));
        }));
        Write<SaveBranchPolicy>(e,"branch-policy","stock_setup",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveBranchPolicyAsync(w,c,t));
        Write<SaveCompanyPolicyDefault>(e,"company-policy-default","approve_finance",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveCompanyPolicyDefaultAsync(w,c,t));
        e.MapGet("/stock-adjustment-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.StockAdjustmentPoliciesAsync(w,t),ct));
        }));
        Write<SaveStockAdjustmentPolicy>(e,"stock-adjustment-policy","approve_finance",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveStockAdjustmentPolicyAsync(w,c,t));
        Write<RecordStockDiscrepancyInvestigation>(e,"stock-discrepancy-investigation","approve_finance",c=>c.SourceId,c=>c.InvestigationId,(s,w,c,t)=>s.RecordStockDiscrepancyInvestigationAsync(w,c,t));
        Read<CycleCountSessionRow>(e,"cycle-counts","stock_read",(s,w,n,o,t)=>s.CycleCountSessionsAsync(w,n,o,t));
        Write<StartCycleCount>(e,"cycle-count-start","stock_manage",c=>c.SourceId,c=>c.SessionId,(s,w,c,t)=>s.StartCycleCountAsync(w,c,t));
        Write<RecordCycleCountLine>(e,"cycle-count-line","stock_manage",c=>c.SourceId,c=>c.SessionId,(s,w,c,t)=>s.RecordCycleCountLineAsync(w,c,t));
        Write<CloseCycleCount>(e,"cycle-count-close","approve_finance",c=>c.SourceId,c=>c.SessionId,(s,w,c,t)=>s.CloseCycleCountAsync(w,c,t));
        e.MapGet("/procurement-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"procurement_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ProcurementPoliciesAsync(w,t),ct));
        }));
        Write<SaveProcurementPolicy>(e,"procurement-policy","approve_finance",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.SaveProcurementPolicyAsync(w,c,t));
        Write<RecordDirectPurchase>(e,"direct-purchase","purchase_receive",c=>c.SourceId,c=>c.PurchaseId,(s,w,c,t)=>s.RecordDirectPurchaseAsync(w,c,t));
        Write<ApproveReceivingVariance>(e,"approve-receiving-variance","approve_purchase",c=>c.SourceId,c=>c.ApprovalId,(s,w,c,t)=>s.ApproveReceivingVarianceAsync(w,c,t));
        Write<ReceiveOrderWithVariance>(e,"receive-order-variance","purchase_receive",c=>c.SourceId,c=>c.ReceiptId,(s,w,c,t)=>s.ReceiveOrderWithVarianceAsync(w,c,t));
        Write<ApproveThreeWayException>(e,"approve-three-way-exception","approve_finance",c=>c.SourceId,c=>c.ApprovalId,(s,w,c,t)=>s.ApproveThreeWayExceptionAsync(w,c,t));
        Write<MatchInvoiceThreeWay>(e,"match-invoice-three-way","ap_invoice",c=>c.SourceId,c=>c.InvoiceId,(s,w,c,t)=>s.MatchInvoiceThreeWayAsync(w,c,t));
        e.MapGet("/shift-close-summaries",(Guid branchId,Guid? shiftId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"report.read",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ShiftCloseSummariesAsync(w,shiftId,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/thermal-print-jobs",(Guid branchId,Guid? terminalId,string? status,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"report.read",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales")??await Access(http,access,branchId,"register.manage",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ThermalPrintJobsAsync(w,terminalId,status,limit??50,offset??0,t),ct));
        }));
        static async Task<(BranchScope? Scope,Guid? BoundTerminal)> ResolvePrintWriteAsync(HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Guid branchId,bool allowApproveClose,CancellationToken ct)
        {
            var sup=await Access(http,access,branchId,"register.manage",ct,"sales")??(allowApproveClose?await Access(http,access,branchId,"approve-close",ct,"sales"):null);
            if(sup is not null)return (sup,null);
            var cashier=await Access(http,access,branchId,"close",ct,"sales");
            if(cashier is null)return (null,null);
            var bound=await DeviceCustody.ResolveAsync(http,db,cfg,cashier,ct);
            return bound is Guid term?(cashier,term):(null,null);
        }
        e.MapPost("/thermal-print-job-report",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ReportPrintOutcome> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var (scope,bound)=await ResolvePrintWriteAsync(http,access,db,cfg,branchId,true,ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.ReportPrintOutcomeAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/thermal-print-job-retry",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RetryPrintJob> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var (scope,bound)=await ResolvePrintWriteAsync(http,access,db,cfg,branchId,true,ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.RetryPrintJobAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/thermal-print-job-resolve",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ResolveUncertainPrintJob> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var (scope,bound)=await ResolvePrintWriteAsync(http,access,db,cfg,branchId,true,ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.ResolveUncertainPrintJobAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/shift-close-reprint",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RequestShiftCloseReprint> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var (scope,bound)=await ResolvePrintWriteAsync(http,access,db,cfg,branchId,true,ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.RequestShiftCloseReprintAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/thermal-test-print",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RequestThermalTestPrint> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var (scope,bound)=await ResolvePrintWriteAsync(http,access,db,cfg,branchId,false,ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.RequestThermalTestPrintAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/printer-configs",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"register.manage",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PrinterConfigsAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/printer-config",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.SavePrinterConfig> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"register.manage",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.SavePrinterConfigAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
#endif
        Read<StockOperationRow>(e,"stock-operations","stock_manage",(s,w,n,o,t)=>s.StockOperationsAsync(w,n,o,false,t));
        Read<StockOperationRow>(e,"stock-approval-queue","approve_finance",(s,w,n,o,t)=>s.StockOperationsAsync(w,n,o,true,t));
        Read<SupplierReturnRow>(e,"supplier-returns","procurement_read",(s,w,n,o,t)=>s.SupplierReturnsAsync(w,n,o,t));
        e.MapGet("/ledger-reconciliation",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.LedgerReconciliationAsync(w,t),ct));
        }));
        Read<PurchaseBatchRow>(e,"purchase-batches","procurement_read",(s,w,n,o,t)=>s.PurchaseBatchesAsync(w,n,o,t));
        e.MapGet("/trial-balance",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.TrialBalanceAsync(w,from,through,t),ct));
        }));
        e.MapGet("/party-statement",(Guid branchId,Guid partyId,string kind,DateOnly from,DateOnly through,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PartyStatementAsync(w,partyId,kind,from,through,limit??50,offset??0,t),ct));
        }));
        Read<LocationRow>(e,"locations","stock_read",(s,w,n,o,t)=>s.LocationsAsync(w,n,o,t));
        Read<ItemRow>(e,"items","stock_read",(s,w,n,o,t)=>s.ItemsAsync(w,n,o,t));
        Read<RecipeRow>(e,"recipes","catalog_read",(s,w,n,o,t)=>s.RecipesAsync(w,n,o,t));
        Read<MenuRow>(e,"menu","menu_read",(s,w,n,o,t)=>s.MenuAsync(w,n,o,t),"sales");
        Read<StockRow>(e,"stock","stock_read",(s,w,n,o,t)=>s.StockAsync(w,n,o,t));
        Read<CatalogRow>(e,"catalog","catalog_read",(s,w,n,o,t)=>s.CatalogAsync(w,n,o,t));
        Read<PartyRow>(e,"parties","party_read",(s,w,n,o,t)=>s.PartiesAsync(w,n,o,t));
        Read<PurchaseRequestRow>(e,"purchase-requests","procurement_read",(s,w,n,o,t)=>s.RequestsAsync(w,n,o,t));
        Read<PurchaseOrderRow>(e,"purchase-orders","procurement_read",(s,w,n,o,t)=>s.OrdersAsync(w,n,o,t));
        Read<ReceivingReportRow>(e,"receiving-reports","procurement_read",(s,w,n,o,t)=>s.ReceiptsAsync(w,n,o,t));
        Read<SupplierInvoiceRow>(e,"supplier-invoices","finance_read",(s,w,n,o,t)=>s.InvoicesAsync(w,n,o,t));
        Read<AccountRow>(e,"accounts","journal_read",(s,w,n,o,t)=>s.AccountsAsync(w,n,o,t));
        Read<CreditRequestRow>(e,"credit-requests","ar_originate",(s,w,n,o,t)=>s.CreditRequestsAsync(w,n,o,false,t));
        Read<CreditRequestRow>(e,"credit-approval-queue","approve_finance",(s,w,n,o,t)=>s.CreditRequestsAsync(w,n,o,true,t));
        Read<CreditInvoiceRow>(e,"credit-invoices","finance_read",(s,w,n,o,t)=>s.CreditInvoicesAsync(w,n,o,t));
        Read<OpenDocumentRow>(e,"documents","finance_read",(s,w,n,o,t)=>s.DocumentsAsync(w,n,o,t));
        Read<AllocationRow>(e,"allocations","finance_read",(s,w,n,o,t)=>s.AllocationsAsync(w,n,o,t));
        Read<JournalRow>(e,"journals","journal_read",(s,w,n,o,t)=>s.JournalsAsync(w,n,o,t));
        e.MapGet("/movements",(Guid branchId,int? limit,int? offset,string? direction,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.MovementsAsync(w,limit??50,offset??0,t,direction),ct));
        }));
        e.MapGet("/credit-policy",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            if(scope is null)return Results.Forbid();
            var row=await tx.ExecuteAsync(scope,(w,t)=>service.CreditPolicyAsync(w,t),ct);
            return row is null?Results.Content("null","application/json"):Results.Json(row);
        }));
        Write<PublishCreditPolicy>(e,"credit-policy","approve_finance",c=>c.SourceId,c=>c.SourceId,(s,w,c,t)=>s.PublishCreditPolicyAsync(w,c,t));
        e.MapGet("/journals/{journalId:guid}",(Guid branchId,Guid journalId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.JournalDetailAsync(w,journalId,t),ct));
        }));
        Write<RequestStockOperation>(e,"request-stock-operation","stock_manage",c=>c.SourceId,c=>c.Command?.RequestId??Guid.Empty,(s,w,c,t)=>s.RequestStockOperationAsync(w,c,t));
        Write<ApproveStockOperation>(e,"approve-stock-operation","approve_finance",c=>c.SourceId,c=>c.Command?.RequestId??Guid.Empty,(s,w,c,t)=>s.ApproveStockOperationAsync(w,c,t));
        Write<StockOperation>(e,"post-stock-operation","stock_manage",c=>c.SourceId,c=>c.RequestId,(s,w,c,t)=>s.PostStockOperationAsync(w,c,t));
        e.MapGet("/popup-stalls",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct)??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PopupStallsAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/popup-stalls/{stallId:guid}/summary",(Guid branchId,Guid stallId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_read",ct)??await Access(http,access,branchId,"report.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PopupStallSummaryAsync(w,stallId,t),ct));
        }));
        e.MapPost("/popup-stall-create",(Guid branchId,Envelope<CreatePopupStall> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,IConfiguration cfg,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_setup",ct);
            if(scope is null)return Results.Forbid();
            if(body?.Command is null)return Results.BadRequest();
            var cmd=body.Command;
#if !(CAFE_OPERATIONAL_STAGING || CAFE_OPERATIONAL_BUSINESS)
            if(Guid.TryParse(cfg["CAFE_QUALIFICATION_TERMINAL"],out var qTerm))cmd=cmd with{TerminalId=qTerm};
#endif
            var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(cmd,Json)));
            var identity=new MutationIdentity("popup-stall-create",body.Key,cmd.SourceId,cmd.StallId.ToString("D"),digest);
            var outcome=await tx.ExecuteMutationAsync(scope,identity,async(w,t)=>{
                var result=await service.CreatePopupStallAsync(w,cmd,t);
                await w.AppendEventAsync("erp.popup-stall-create",JsonSerializer.Serialize(new{stallId=cmd.StallId,locationId=cmd.LocationId,drawerId=cmd.DrawerId},Json),t);
                return JsonSerializer.Serialize(result,Json);
            },ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(outcome.Json),outcome.Replayed});
        }));
        Write<UpdatePopupStall>(e,"popup-stall-update","stock_setup",c=>c.SourceId,c=>c.StallId,(s,w,c,t)=>s.UpdatePopupStallAsync(w,c,t));
        Write<LoadPopupStallStock>(e,"popup-stall-load-stock","stock_manage",c=>c.SourceId,c=>c.TransferId,(s,w,c,t)=>s.LoadPopupStallStockAsync(w,c,t));
        Write<ReturnPopupStallStock>(e,"popup-stall-return-stock","stock_manage",c=>c.SourceId,c=>c.TransferId,(s,w,c,t)=>s.ReturnPopupStallStockAsync(w,c,t));
        Write<ClosePopupStall>(e,"popup-stall-close","stock_manage",c=>c.SourceId,c=>c.StallId,(s,w,c,t)=>s.ClosePopupStallAsync(w,c,t));
        Write<CreatePurchaseBatch>(e,"purchase-batch-request","purchase_request",c=>c.SourceId,c=>c.BatchId,(s,w,c,t)=>s.CreatePurchaseBatchAsync(w,c,t));
        Write<ApprovePurchaseBatch>(e,"purchase-batch-approve","approve_purchase",c=>c.SourceId,c=>c.BatchId,(s,w,c,t)=>s.ApprovePurchaseBatchAsync(w,c,t));
        Write<OrderPurchaseBatch>(e,"purchase-batch-order","purchase_order",c=>c.SourceId,c=>c.BatchId,(s,w,c,t)=>s.OrderPurchaseBatchAsync(w,c,t));
        Write<ReceivePurchaseBatch>(e,"purchase-batch-receive","purchase_receive",c=>c.SourceId,c=>c.BatchId,(s,w,c,t)=>s.ReceivePurchaseBatchAsync(w,c,t));
        Write<RequestReceivable>(e,"request-receivable","ar_originate",c=>c.SourceId,c=>c.Command?.DocumentId??Guid.Empty,(s,w,c,t)=>s.RequestReceivableAsync(w,c,t));
        Write<ApproveReceivable>(e,"approve-receivable","approve_finance",c=>c.SourceId,c=>c.Command?.DocumentId??Guid.Empty,(s,w,c,t)=>s.ApproveReceivableAsync(w,c,t));
        Write<OriginateReceivable>(e,"originate-receivable","ar_originate",c=>c.SourceId,c=>c.DocumentId,(s,w,c,t)=>s.OriginateReceivableAsync(w,c,t));
        Write<SaveLocation>(e,"location","stock_setup",c=>c.SourceId,c=>c.LocationId,(s,w,c,t)=>s.SaveLocationAsync(w,c,t));
        Write<SaveItem>(e,"item","stock_setup",c=>c.SourceId,c=>c.ItemId,(s,w,c,t)=>s.SaveItemAsync(w,c,t));
        Write<PublishRecipe>(e,"recipe-version","catalog_write",c=>c.SourceId,c=>c.RecipeId,(s,w,c,t)=>s.PublishRecipeAsync(w,c,t));
        Write<CreateStockKey>(e,"stock-key","stock_setup",c=>c.SourceId,c=>c.Key?.ItemId??Guid.Empty,(s,w,c,t)=>s.CreateStockKeyAsync(w,c,t));
        Write<SaveParty>(e,"party","party_write",c=>c.SourceId,c=>c.PartyId,(s,w,c,t)=>s.SavePartyAsync(w,c,t));
        Write<SaveCatalogVariant>(e,"catalog-variant","catalog_write",c=>c.SourceId,c=>c.VariantId,(s,w,c,t)=>s.SaveCatalogAsync(w,c,t));
    }
    private static void MapExpenseRequests(RouteGroupBuilder e)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        e.MapGet("/expense-categories",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ExpenseCategoriesAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/expense-requests",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ExpenseRequestsAsync(w,limit??50,offset??0,t),ct));
        }));
        e.MapGet("/expense-allowances",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ExpenseAllowancesAsync(w,t),ct));
        }));
        e.MapGet("/daily-expense-schedules",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DailyExpenseSchedulesAsync(w,t),ct));
        }));
        e.MapGet("/closing-daily-expenses",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ClosingDailyExpensesAsync(w,t),ct));
        }));
        e.MapGet("/daily-expense-carry",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DailyExpenseCarryQueueAsync(w,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.ExpenseCategoryCommand>(e,"expense-category","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishExpenseCategoryAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.RetireExpenseCategory>(e,"retire-expense-category","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.RetireExpenseCategoryAsync(a,r,c,t));
        e.MapGet("/expense-category-risks",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ExpenseCategoryRisksAsync(w,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishExpenseCategoryRisk>(e,"expense-category-risk","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishExpenseCategoryRiskAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishExpenseAllowance>(e,"expense-allowance","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishExpenseAllowanceAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishDailyExpenseSchedule>(e,"daily-expense-schedule","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishDailyExpenseScheduleAsync(a,r,c,t));
        e.MapGet("/opening-float-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.OpeningFloatPoliciesAsync(w,t),ct));
        }));
        e.MapGet("/opening-registers",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.OpeningRegistersAsync(w,t),ct));
        }));
        e.MapGet("/opening-eligible-cashiers",(Guid branchId,Guid drawerId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.EligibleOpeningCashiersAsync(w,drawerId,t),ct));
        }));
        e.MapGet("/opening-additional-fundings",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.OpeningAdditionalFundingsAsync(w,t),ct));
        }));
        e.MapGet("/shift-cash-transfers",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ShiftCashTransfersAsync(w,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishOpeningFloatPolicy>(e,"opening-float-policy","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishOpeningFloatPolicyAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.ApproveOpeningAdditionalFunding>(e,"opening-additional-funding","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.ApproveOpeningAdditionalFundingAsync(a,r,c,t));
        e.MapGet("/closing-disposition-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ClosingDispositionPoliciesAsync(w,t),ct));
        }));
        e.MapGet("/closing-drop-queue",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ClosingDropQueueAsync(w,t),ct));
        }));
        e.MapGet("/closing-custody-review",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ClosingCustodyReviewAsync(w,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishClosingDispositionPolicy>(e,"closing-disposition-policy","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishClosingDispositionPolicyAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.AcknowledgeDropRecipient>(e,"drop-recipient-ack","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.AcknowledgeDropRecipientAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.VerifyNextShiftTransfer>(e,"verify-next-shift-transfer","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.VerifyNextShiftTransferAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.RecordClosingTreasuryDeposit>(e,"closing-treasury-deposit","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.RecordClosingTreasuryDepositAsync(a,r,c,t));
        e.MapGet("/discrepancy-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DiscrepancyPoliciesAsync(w,t),ct));
        }));
        e.MapGet("/discrepancy-investigations",(Guid branchId,Guid? shiftId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DiscrepancyInvestigationsAsync(w,shiftId,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishDiscrepancyPolicy>(e,"discrepancy-policy","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishDiscrepancyPolicyAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.RecordDiscrepancyInvestigation>(e,"discrepancy-investigation","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.RecordDiscrepancyInvestigationAsync(a,r,c,t));
        e.MapGet("/price-schedules",(Guid branchId,Guid? variantId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_read",ct)??await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PriceSchedulesAsync(w,variantId,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/price-schedule",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.PublishPriceSchedule> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"catalog_write",ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.PublishPriceScheduleAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/discount-governances",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DiscountGovernancesAsync(w,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishDiscountGovernance>(e,"discount-governance","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishDiscountGovernanceAsync(a,r,c,t));
        e.MapGet("/discount-rules",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DiscountRulesAsync(w,limit??50,offset??0,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishDiscountRule>(e,"discount-rule","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishDiscountRuleAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.ApproveDiscretionaryDiscount>(e,"discount-approval","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.ApproveDiscretionaryDiscountAsync(a,r,c,t));
        e.MapGet("/discount-approvals",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            if(scope is null)return Results.Forbid();
            Guid? terminal=null;
            if(scope.Action=="shift.read")
            {
                terminal=await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct);
                if(terminal is null)return Results.Forbid();
            }
            return Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.DiscountApprovalsAsync(w,terminal,t),ct));
        }));
        e.MapPost("/confirm-priced-cart",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ConfirmPricedCart> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command?.Custody is null)return Results.BadRequest();
            var terminal=body.Command.Custody.TerminalId;
            if(terminal==Guid.Empty||await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct)!=terminal)return Results.Forbid();
            var result=await service.ConfirmPricedCartAsync(scope,new(body.Command.SaleId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/credit-prep-policies",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.CreditPrepPoliciesAsync(w,t),ct));
        }));
        e.MapPost("/credit-prep-proposal",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.ProposeCreditPreparation> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command?.Custody is null)return Results.BadRequest();
            var terminal=body.Command.Custody.TerminalId;
            if(terminal==Guid.Empty||await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct)!=terminal)return Results.Forbid();
            var result=await service.ProposeCreditPreparationAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapGet("/credit-prep-proposals",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.CreditPrepProposalsAsync(w,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.PublishCreditPrepPolicy>(e,"credit-prep-policy","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.PublishCreditPrepPolicyAsync(a,r,c,t));
        e.MapGet("/credit-prep-entitlements",(Guid branchId,Guid? saleId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"approve-cash-operation",ct,"sales")??await Access(http,access,branchId,"shift.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.CreditPrepEntitlementsAsync(w,saleId,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.AuthorizeCreditPreparation>(e,"credit-prep-authorize","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.AuthorizeCreditPreparationAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.SubmitExpenseRequest>(e,"expense-request","drawer-operation-complete",c=>c.SourceId,(s,a,r,c,approval,t)=>s.SubmitExpenseRequestAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.WithdrawExpenseRequest>(e,"withdraw-expense-request","drawer-operation-complete",c=>c.SourceId,(s,a,r,c,approval,t)=>s.WithdrawExpenseRequestAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.DecideExpenseRequest>(e,"expense-decision","approve-cash-operation",c=>c.SourceId,(s,a,r,c,approval,t)=>s.DecideExpenseRequestAsync(a,r,c,approval,t));
        // CX-08 Vertical 1: R04-D24, R04-D25, R04-D26 (Assisted AP/AR allocation, party terms/overdue & balance adjustments)
        e.MapGet("/allocation-suggestion",(Guid branchId,Guid partyId,string kind,long amountCentavos,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.SuggestOldestFirstAllocationAsync(w,partyId,kind,amountCentavos,t),ct));
        }));
        Write<AllocateAssisted>(e,"allocate-assisted","settle_document",c=>c.SourceId,c=>c.PartyId,(s,w,c,t)=>s.AllocateAssistedAsync(w,c,t));
        Write<ApplyAdvanceToDocument>(e,"apply-advance","settle_document",c=>c.SourceId,c=>c.ApplicationId,(s,w,c,t)=>s.ApplyAdvanceToDocumentAsync(w,c,t));
        e.MapGet("/party-advances",(Guid branchId,Guid? partyId,string? kind,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PartyAdvancesAsync(w,partyId,kind,limit??50,offset??0,t),ct));
        }));
        Write<PublishPartyCreditTerms>(e,"party-credit-terms","approve_finance",c=>c.SourceId,c=>c.RevisionId,(s,w,c,t)=>s.PublishPartyCreditTermsAsync(w,c,t));
        e.MapGet("/party-credit-terms",(Guid branchId,Guid? partyId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PartyCreditTermsAsync(w,partyId,limit??50,offset??0,t),ct));
        }));
        Write<ApproveOverdueException>(e,"overdue-exception-approve","approve_finance",c=>c.SourceId,c=>c.ExceptionId,(s,w,c,t)=>s.ApproveOverdueExceptionAsync(w,c,t));
        e.MapGet("/party-obligations",(Guid branchId,string kind,DateOnly asOf,Guid? partyId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PartyObligationsAsync(w,kind,asOf,partyId,limit??50,offset??0,t),ct));
        }));
        Write<RequestBalanceAdjustment>(e,"balance-adjustment-request","settle_document",c=>c.SourceId,c=>c.AdjustmentId,(s,w,c,t)=>s.RequestBalanceAdjustmentAsync(w,c,t));
        Write<DecideBalanceAdjustment>(e,"balance-adjustment-decide","approve_finance",c=>c.SourceId,c=>c.AdjustmentId,(s,w,c,t)=>s.DecideBalanceAdjustmentAsync(w,c,t));
        Read(e,"balance-adjustments","finance_read",(s,w,l,o,t)=>s.BalanceAdjustmentsAsync(w,l,o,t));
        // CX-08 Vertical 2: R04-D27, R04-D28, R04-D29 (Standard cafe accounting, monthly period close & internal-only fiscal gate)
        Write<ProvisionStandardCafeAccounting>(e,"standard-accounting-provision","approve_finance",c=>c.SourceId,c=>c.SetupId,(s,w,c,t)=>s.ProvisionStandardCafeAccountingAsync(w,c,t));
        e.MapGet("/standard-accounting-profile",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct)??await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.StandardAccountingProfileAsync(w,t),ct));
        }));
        Write<OpenMonthlyPeriod>(e,"monthly-period-open","approve_finance",c=>c.SourceId,c=>c.PeriodId,(s,w,c,t)=>s.OpenMonthlyPeriodAsync(w,c,t));
        Write<CloseMonthlyPeriod>(e,"monthly-period-close","approve_finance",c=>c.SourceId,c=>c.CloseId,(s,w,c,t)=>s.CloseMonthlyPeriodAsync(w,c,t));
        Read<AccountingPeriodRow>(e,"accounting-periods","journal_read",(s,w,n,o,t)=>s.AccountingPeriodsAsync(w,n,o,t));
        Read(e,"monthly-period-closes","journal_read",(s,w,l,o,t)=>s.MonthlyPeriodClosesAsync(w,l,o,t));
        e.MapGet("/fiscal-compliance-status",(Guid branchId,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct)??await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.FiscalComplianceStatusAsync(w,t),ct));
        }));
        Write<StatutoryInvoiceAttempt>(e,"statutory-invoice-issue","approve_finance",c=>c.SourceId,c=>c.DocumentId,(s,w,c,t)=>s.IssueStatutoryInvoiceAsync(w,c,t));
        // CX-08 Vertical 3: R04-D30, R04-D31, R04-D32 (Practical cafe reservations, simple table workspace, transfers & bill splitting)
        e.MapGet("/cafe-tables",(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"menu.read",ct,"sales")??await Access(http,access,branchId,"booking.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.CafeTablesAsync(w,limit??50,offset??0,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.SaveCafeTable>(e,"cafe-table","booking-revise",c=>c.SourceId,(s,a,r,c,approval,t)=>s.SaveCafeTableAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.UpdateTableStatus>(e,"cafe-table-status","confirm-cart",c=>c.SourceId,(s,a,r,c,approval,t)=>s.UpdateTableStatusAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.TransferTableOrder>(e,"cafe-table-transfer","confirm-cart",c=>c.SourceId,(s,a,r,c,approval,t)=>s.TransferTableOrderAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.SplitOrderDraft>(e,"order-draft-split","confirm-cart",c=>c.SourceId,(s,a,r,c,approval,t)=>s.SplitOrderDraftAsync(a,r,c,t));
        e.MapGet("/cafe-reservations",(Guid branchId,string? status,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"booking.read",ct,"sales")??await Access(http,access,branchId,"menu.read",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.CafeReservationsAsync(w,status,limit??50,offset??0,t),ct));
        }));
        ExpenseWrite<Cafe.Api.Modules.Sales.CreateCafeReservation>(e,"cafe-reservation","booking-reserve",c=>c.SourceId,(s,a,r,c,approval,t)=>s.CreateCafeReservationAsync(a,r,c,t));
        ExpenseWrite<Cafe.Api.Modules.Sales.UpdateCafeReservation>(e,"cafe-reservation-update","booking-revise",c=>c.SourceId,(s,a,r,c,approval,t)=>s.UpdateCafeReservationAsync(a,r,c,t));
        // CX-08 Vertical 4: R04-D33, R04-D34, R04-D35 (External payroll working-hour CSV/XLSX exports & attendance/custody link separation)
        e.MapGet("/payroll-working-hours",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct)??await Access(http,access,branchId,"journal_read",ct);
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.PayrollWorkingHoursAsync(w,from,through,t),ct));
        }));
        e.MapGet("/payroll-working-hours.csv",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct)??await Access(http,access,branchId,"journal_read",ct);
            if(scope is null)return Results.Forbid();
            var file=await tx.ExecuteAsync(scope,(w,t)=>service.ExportPayrollWorkingHoursCsvAsync(w,from,through,t),ct);
            return Results.File(file.Bytes,file.ContentType,file.FileName);
        }));
        e.MapGet("/payroll-working-hours.xlsx",(Guid branchId,DateOnly from,DateOnly through,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"finance_read",ct)??await Access(http,access,branchId,"journal_read",ct);
            if(scope is null)return Results.Forbid();
            var file=await tx.ExecuteAsync(scope,(w,t)=>service.ExportPayrollWorkingHoursXlsxAsync(w,from,through,t),ct);
            return Results.File(file.Bytes,file.ContentType,file.FileName);
        }));
        e.MapGet("/shift-attendance-links",(Guid branchId,Guid? shiftId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"shift.read",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ShiftAttendanceLinksAsync(w,shiftId,limit??50,offset??0,t),ct));
        }));
        // CX-08 Vertical 5 (R02 residual): Native Customer Receipt & Kitchen Ticket thermal print jobs
        e.MapPost("/customer-receipt-print",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RequestCustomerReceiptPrint> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var isSupervisor=await Access(http,access,branchId,"register.manage",ct,"sales") is not null
                          ||await Access(http,access,branchId,"approve-close",ct,"sales") is not null;
            Guid? bound=null;
            if(!isSupervisor)
            {
                bound=await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct);
                if(bound is null)return Results.Forbid();
            }
            var result=await service.RequestCustomerReceiptThermalPrintAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/kitchen-ticket-print",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RequestKitchenTicketPrint> body,HttpContext http,IBranchAccess access,Cafe.Api.Persistence.CafeDbContext db,IConfiguration cfg,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var kitchenScope=await Access(http,access,branchId,"kitchen-ack",ct,"sales");
            var scope=kitchenScope??await Access(http,access,branchId,"confirm-cart",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            Guid? bound=null;
            if(kitchenScope is null)
            {
                var isSupervisor=await Access(http,access,branchId,"register.manage",ct,"sales") is not null
                              ||await Access(http,access,branchId,"approve-close",ct,"sales") is not null;
                if(!isSupervisor)
                {
                    bound=await DeviceCustody.ResolveAsync(http,db,cfg,scope,ct);
                    if(bound is null)return Results.Forbid();
                }
            }
            var result=await service.RequestKitchenTicketThermalPrintAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct,bound);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));

        // M01 Original #38: Onboarding CSV import (dry-run validation, duplicate detection/resolution & idempotent commit)
        e.MapPost("/onboarding-import-dry-run",(Guid branchId,Envelope<OnboardingImportDryRun> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"stock_setup",ct)??await Access(http,access,branchId,"party_write",ct)??await Access(http,access,branchId,"stock_read",ct);
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await tx.ExecuteAsync(scope,(w,t)=>service.OnboardingImportDryRunAsync(w,body.Command,t),ct);
            return Results.Ok(new{result,replayed=false});
        }));
        e.MapPost("/onboarding-import-commit",(Guid branchId,Envelope<OnboardingImportCommit> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            if(body.Command is null||body.Command.BatchId==Guid.Empty)return Results.BadRequest();
            var perm=body.Command.EntityKind=="Parties"?"party_write":"stock_setup";
            var scope=await Access(http,access,branchId,perm,ct);
            if(scope is null)return Results.Forbid();
            var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body.Command,Json)));
            var identity=new MutationIdentity("onboarding-import-commit",body.Key,body.Command.SourceId,body.Command.BatchId.ToString("D"),digest);
            var outcome=await tx.ExecuteMutationAsync(scope,identity,async(w,t)=>{
                var result=await service.OnboardingImportCommitAsync(w,body.Command,t);
                await w.AppendEventAsync("erp.onboarding-import-commit",JsonSerializer.Serialize(new{batchId=body.Command.BatchId,entityKind=body.Command.EntityKind},Json),t);
                return JsonSerializer.Serialize(result,Json);
            },ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(outcome.Json),outcome.Replayed});
        }));

        // M01 R04-D06 / R04-D10: Non-expense shift obligation handover
        e.MapGet("/shift-obligation-handovers",(Guid branchId,string? state,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"shift.read",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales");
            return scope is null?Results.Forbid():Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>service.ShiftObligationHandoversAsync(w,state,limit??50,offset??0,t),ct));
        }));
        e.MapPost("/shift-obligation-handover",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.RecordShiftObligationHandover> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"close",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.RecordShiftObligationHandoverAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
        e.MapPost("/shift-obligation-assume",(Guid branchId,Envelope<Cafe.Api.Modules.Sales.AssumeShiftObligationHandover> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,"confirm-cart",ct,"sales")??await Access(http,access,branchId,"open",ct,"sales")??await Access(http,access,branchId,"close",ct,"sales")??await Access(http,access,branchId,"approve-close",ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await service.AssumeShiftObligationHandoverAsync(scope,new(body.Command.SourceId,body.Key),body.Command,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
#endif
    }
    private static void ExpenseWrite<T>(RouteGroupBuilder e,string path,string permission,Func<T,Guid> source,Func<Cafe.Api.Modules.Sales.SalesTransactions,BranchScope,Cafe.Api.Modules.Sales.SalesRequest,T,ApprovalContext,CancellationToken,Task<MutationOutcome>> effect) where T:class
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        e.MapPost("/"+path,(Guid branchId,Envelope<T> body,HttpContext http,IBranchAccess access,Cafe.Api.Modules.Sales.SalesTransactions service,ApprovalContext approval,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,permission,ct,"sales");
            if(scope is null)return Results.Forbid();if(body.Command is null)return Results.BadRequest();
            var result=await effect(service,scope,new(source(body.Command),body.Key),body.Command,approval,ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(result.Json),result.Replayed});
        }));
#endif
    }
    private static void Read<T>(RouteGroupBuilder group,string path,string permission,Func<PostgresErpTransactions,PlatformWork,int,int,CancellationToken,Task<List<T>>> read,string feature="erp")
    {
        group.MapGet("/"+path,(Guid branchId,int? limit,int? offset,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,permission,ct,feature);
            if(scope is null)return Results.Forbid();
            return Results.Ok(await tx.ExecuteAsync(scope,(w,t)=>read(service,w,limit??50,offset??0,t),ct));
        }));
    }
    private static void Write<T>(RouteGroupBuilder group,string path,string permission,Func<T,Guid> source,Func<T,Guid> resource,Func<PostgresErpTransactions,PlatformWork,T,CancellationToken,Task<ErpResult>> write) where T:class
    {
        group.MapPost("/"+path,(Guid branchId,Envelope<T> body,HttpContext http,IBranchAccess access,IPlatformTransactions tx,PostgresErpTransactions service,CancellationToken ct)=>Safe(async()=>{
            var scope=await Access(http,access,branchId,permission,ct);
            if(scope is null)return Results.Forbid();
            if(body.Command is null||resource(body.Command)==Guid.Empty)return Results.BadRequest();
            var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(body.Command,Json)));
            var identity=new MutationIdentity(path,body.Key,source(body.Command),resource(body.Command).ToString("D"),digest);
            var outcome=await tx.ExecuteMutationAsync(scope,identity,async(w,t)=>{
                var result=await write(service,w,body.Command,t);
                await w.AppendEventAsync("erp."+path,JsonSerializer.Serialize(new{resourceId=resource(body.Command)},Json),t);
                return JsonSerializer.Serialize(result,Json);
            },ct);
            return Results.Ok(new{result=JsonSerializer.Deserialize<JsonElement>(outcome.Json),outcome.Replayed});
        }));
    }
}
#endif
