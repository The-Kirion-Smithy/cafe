using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Sales;

public sealed record ShiftAttendanceLinkRow(
    Guid LinkId, Guid ShiftId, Guid CashierActorId, Guid? EmployeeId, string? EmployeeCode,
    string? EmployeeName, Guid? AttendanceId, bool ClockedInAtShiftOpen, bool CustodyAuthorityDistinct,
    string ShiftState, DateTimeOffset LinkedAt);

public sealed partial class SalesTransactions
{
    private static async Task RecordShiftAttendanceLink(Sql s, Guid shiftId)
    {
#if (CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS)
        var emp = await s.Read("""
            SELECT e.employee_id,
              (SELECT a.attendance_id FROM platform_attendance a
               WHERE a.branch_id=e.branch_id AND a.employee_id=e.employee_id AND a.clock_out IS NULL
               ORDER BY a.clock_in DESC LIMIT 1)
            FROM platform_employee e
            WHERE e.branch_id=@b AND e.actor_id=@actor AND e.active
            LIMIT 1
            """, r => (EmployeeId: r.GetGuid(0), AttendanceId: r.IsDBNull(1) ? (Guid?)null : r.GetGuid(1)), ("actor", s.Actor));

        Guid? empId = emp.Count == 1 ? emp[0].EmployeeId : null;
        Guid? attId = emp.Count == 1 ? emp[0].AttendanceId : null;
        await s.Change("""
            INSERT INTO sales_shift_attendance_link(branch_id,link_id,shift_id,cashier_actor_id,employee_id,attendance_id,clocked_in_at_shift_open,custody_authority_distinct)
            VALUES(@b,@lid,@sh,@actor,@emp,@att,@clocked,true)
            """, ("lid", Guid.NewGuid()), ("sh", shiftId), ("actor", s.Actor), ("emp", empId), ("att", attId), ("clocked", attId.HasValue));
#else
        await Task.CompletedTask;
#endif
    }

    public Task<List<ShiftAttendanceLinkRow>> ShiftAttendanceLinksAsync(PlatformWork w, Guid? shiftId, int limit, int offset, CancellationToken ct)
    {
        ChannelsAndDraftsEnabled();
        var ok = w.Scope.Feature == "sales" && w.Scope.Action is "shift.read" or "approve-close" or "approve-cash-operation";
        if (!ok) throw new UnauthorizedAccessException();
        if (limit is < 1 or > 100 || offset < 0) throw new ArgumentException("Valid page required");
        return new Sql(w, ct).Read("""
            SELECT l.link_id, l.shift_id, l.cashier_actor_id, l.employee_id, e.employee_code, e.display_name,
              l.attendance_id, l.clocked_in_at_shift_open, l.custody_authority_distinct, sh.state, l.linked_at
            FROM sales_shift_attendance_link l
            JOIN sales_shift sh ON sh.branch_id=l.branch_id AND sh.shift_id=l.shift_id
            LEFT JOIN platform_employee e ON e.branch_id=l.branch_id AND e.employee_id=l.employee_id
            WHERE l.branch_id=@b AND (@sh IS NULL OR l.shift_id=@sh)
            ORDER BY l.linked_at DESC, l.link_id LIMIT @limit OFFSET @offset
            """,
            r => new ShiftAttendanceLinkRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2),
                r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetGuid(6),
                r.GetBoolean(7), r.GetBoolean(8), r.GetString(9), new DateTimeOffset(r.GetDateTime(10), TimeSpan.Zero)),
            ("sh", shiftId), ("limit", limit), ("offset", offset));
    }
}
