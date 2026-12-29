using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record ClosingDailyExpenseRow(Guid RequestId,Guid ShiftId,Guid CategoryId,string Description,long AmountCentavos,DateOnly BusinessDate,Guid OriginalCashierId);
public sealed record DailyExpenseCarryRow(Guid RequestId,Guid ShiftId,Guid CategoryId,DateOnly ObligationBusinessDate,string Description,long AmountCentavos,Guid OriginalCashierId);

public sealed partial class SalesTransactions
{
    public Task<List<DailyExpenseCarryRow>> DailyExpenseCarryQueueAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT r.request_id,r.shift_id,r.category_id,r.scheduled_business_date,r.description,r.amount_centavos,r.requested_by
            FROM sales_daily_expense_handover h JOIN sales_expense_request r ON r.branch_id=h.branch_id AND r.request_id=h.request_id
            JOIN sales_shift sh ON sh.branch_id=h.branch_id AND sh.shift_id=h.shift_id
            WHERE h.branch_id=@b AND sh.state='Closed'
              AND NOT EXISTS(SELECT 1 FROM sales_expense_request n WHERE n.branch_id=r.branch_id AND n.carried_from_request_id=r.request_id)
            ORDER BY r.scheduled_business_date,r.category_id,r.request_id
            """,x=>new DailyExpenseCarryRow(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),DateOnly.FromDateTime(x.GetDateTime(3)),x.GetString(4),x.GetInt64(5),x.GetGuid(6)));
    }

    public Task<List<ClosingDailyExpenseRow>> ClosingDailyExpensesAsync(PlatformWork w,CancellationToken ct)
    {
        ExpenseRequestsEnabled();
        if(w.Scope.Feature!="sales"||w.Scope.Action is not ("shift.read" or "approve-cash-operation" or "approve-close"))throw new UnauthorizedAccessException();
        return new Sql(w,ct).Read("""
            SELECT r.request_id,r.shift_id,r.category_id,r.description,r.amount_centavos,r.scheduled_business_date,r.requested_by
            FROM sales_expense_request r JOIN sales_shift sh ON sh.branch_id=r.branch_id AND sh.shift_id=r.shift_id
            WHERE r.branch_id=@b AND sh.state IN ('Counted','ClosingAuthorization') AND (@manager OR sh.cashier_id=@actor)
              AND r.schedule_revision_id IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=r.branch_id AND o.operation_id=r.request_id)
              AND NOT EXISTS(SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=r.branch_id AND d.request_id=r.request_id AND d.kind IN ('Rejected','Withdrawn'))
              AND NOT EXISTS(SELECT 1 FROM sales_expense_request n WHERE n.branch_id=r.branch_id AND n.carried_from_request_id=r.request_id)
            ORDER BY sh.opened_at,r.created_at,r.request_id
            """,x=>new ClosingDailyExpenseRow(x.GetGuid(0),x.GetGuid(1),x.GetGuid(2),x.GetString(3),x.GetInt64(4),DateOnly.FromDateTime(x.GetDateTime(5)),x.GetGuid(6)),
            ("manager",w.Scope.Action is "approve-cash-operation" or "approve-close"),("actor",w.Scope.ActorId));
    }

    private static async Task RecordDailyExpenseHandovers(Sql s,Shift sh,Count count,IReadOnlyList<Guid>? listed,Guid closeSource)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var obligations=await s.Read("""
            SELECT r.request_id FROM sales_expense_request r
            WHERE r.branch_id=@b AND r.shift_id=@shift AND r.schedule_revision_id IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM sales_drawer_operation o WHERE o.branch_id=r.branch_id AND o.operation_id=r.request_id)
              AND NOT EXISTS(SELECT 1 FROM sales_expense_decision d WHERE d.branch_id=r.branch_id AND d.request_id=r.request_id AND d.kind IN ('Rejected','Withdrawn'))
              AND NOT EXISTS(SELECT 1 FROM sales_expense_request n WHERE n.branch_id=r.branch_id AND n.carried_from_request_id=r.request_id)
            ORDER BY r.request_id
            """,x=>x.GetGuid(0),("shift",sh.Id));
        var submitted=listed?.OrderBy(x=>x).ToArray()??Array.Empty<Guid>();
        Must(submitted.Length==submitted.Distinct().Count()&&obligations.SequenceEqual(submitted),"Classify every outstanding daily expense for handover");
        var reason="Outstanding daily expense carried by exact shift close";
        foreach(var request in obligations)
            await s.Change("INSERT INTO sales_daily_expense_handover(branch_id,request_id,shift_id,count_version,close_source_id,actor,reason) VALUES(@b,@id,@shift,@version,@source,@actor,@reason)",
                ("id",request),("shift",sh.Id),("version",count.Version),("source",closeSource),("actor",s.Actor),("reason",reason));
#else
        await Task.CompletedTask;
#endif
    }
}
