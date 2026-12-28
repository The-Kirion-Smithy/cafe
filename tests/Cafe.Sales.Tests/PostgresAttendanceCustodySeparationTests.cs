#if SALES_PLATFORM && CAFE_BOOKING_STOCK
using System;
using System.Threading.Tasks;
using Cafe.Api.Modules.Erp;
using Cafe.Api.Modules.Sales;
using Cafe.Api.Platform;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Cafe.Sales.Tests;

public sealed partial class PostgresSalesTests
{
    [Fact]
    public async Task Attendance_and_cashier_custody_remain_distinct_but_linked_workflows()
    {
        await using var f = await Fixture.Create();

        // 1) Barista who IS clocked into attendance, WITHOUT sales:open grant
        var baristaActor = Id(); var baristaSess = Id(); var baristaEmp = Id(); var baristaAtt = Id();
        await f.Sql("INSERT INTO named_users(\"Id\",\"Username\",\"DisplayName\",\"PasswordHash\",\"IsOwner\") VALUES(@a,'barista-nocash-'||@a::text,'Barista NoCash','h',false)", ("a", baristaActor));
        await f.Sql("INSERT INTO branch_members(\"BranchId\",\"ActorId\",\"Enabled\") VALUES(@b,@a,true)", ("a", baristaActor));
        await f.Sql("INSERT INTO platform_employee(branch_id,employee_id,actor_id,employee_code,display_name,active,version) VALUES(@b,@eid,@a,'EMP-BAR','Barista NoCash',true,0)",
            ("eid", baristaEmp), ("a", baristaActor));
        await f.Sql("INSERT INTO platform_attendance(branch_id,attendance_id,employee_id,clock_in,clock_out,version) VALUES(@b,@aid,@eid,now()-interval '1 hour',NULL,0)",
            ("aid", baristaAtt), ("eid", baristaEmp));

        // R04-D35: Being clocked into attendance NEVER grants cashier shift/drawer custody!
        await using (var db = new Cafe.Api.Persistence.CafeDbContext(new DbContextOptionsBuilder<Cafe.Api.Persistence.CafeDbContext>().UseNpgsql(f.ConnectionString).Options))
        {
            db.Sessions.Add(new(baristaSess, baristaActor, SessionTokens.Digest(SessionTokens.Generate()), DateTimeOffset.UtcNow.AddHours(1), false));
            await db.SaveChangesAsync();
            var access = new BranchAccess(db);
            Assert.Null(await access.RequireAsync(baristaSess, f.Branch, "sales", "open", default));
        }

        // 2) Named cashier WITH explicit role permission sales:open AND active attendance punch -> shift opens & links attendance!
        var namedCashier = Id(); var namedSess = Id(); var roleId = Id(); var cashierEmp = Id(); var cashierAtt = Id(); var shiftId = Id();
        await f.Sql("INSERT INTO named_users(\"Id\",\"Username\",\"DisplayName\",\"PasswordHash\",\"IsOwner\") VALUES(@a,'cashier-linked-'||@a::text,'Cashier Linked','h',false)", ("a", namedCashier));
        await f.Sql("INSERT INTO branch_members(\"BranchId\",\"ActorId\",\"Enabled\") VALUES(@b,@a,true)", ("a", namedCashier));
        await f.Sql("INSERT INTO branch_roles(\"BranchId\",\"RoleId\",\"Name\") VALUES(@b,@r,'CashierCustody')", ("r", roleId));
        await f.Sql("INSERT INTO role_permissions(\"BranchId\",\"RoleId\",\"Feature\",\"Action\") VALUES(@b,@r,'sales','open'),(@b,@r,'sales','shift.read')", ("r", roleId));
        await f.Sql("INSERT INTO role_assignments(\"BranchId\",\"ActorId\",\"RoleId\") VALUES(@b,@a,@r)", ("a", namedCashier), ("r", roleId));
        await f.Sql("INSERT INTO platform_employee(branch_id,employee_id,actor_id,employee_code,display_name,active,version) VALUES(@b,@eid,@a,'EMP-CASH','Cashier Linked',true,0)",
            ("eid", cashierEmp), ("a", namedCashier));
        await f.Sql("INSERT INTO platform_attendance(branch_id,attendance_id,employee_id,clock_in,clock_out,version) VALUES(@b,@aid,@eid,now()-interval '30 minutes',NULL,0)",
            ("aid", cashierAtt), ("eid", cashierEmp));

        await using (var db = new Cafe.Api.Persistence.CafeDbContext(new DbContextOptionsBuilder<Cafe.Api.Persistence.CafeDbContext>().UseNpgsql(f.ConnectionString).Options))
        {
            db.Sessions.Add(new(namedSess, namedCashier, SessionTokens.Digest(SessionTokens.Generate()), DateTimeOffset.UtcNow.AddHours(1), false));
            await db.SaveChangesAsync();
            var access = new BranchAccess(db);
            var erp = new PostgresErpTransactions();
            var sales = new SalesTransactions(new PlatformTransactions(db, access), erp, access, erp);
            var scope = await access.RequireAsync(namedSess, f.Branch, "sales", "open", default) ?? throw new UnauthorizedAccessException();
            await sales.OpenAsync(scope, new(Id(), "linked-open"), new(shiftId, f.Drawer, f.Terminal, 0));
        }

        Assert.True(await f.Scalar<bool>("SELECT clocked_in_at_shift_open FROM sales_shift_attendance_link WHERE branch_id=@b AND shift_id=@sh", ("sh", shiftId)));
        Assert.Equal(cashierEmp, await f.Scalar<Guid>("SELECT employee_id FROM sales_shift_attendance_link WHERE branch_id=@b AND shift_id=@sh", ("sh", shiftId)));
        Assert.Equal(cashierAtt, await f.Scalar<Guid>("SELECT attendance_id FROM sales_shift_attendance_link WHERE branch_id=@b AND shift_id=@sh", ("sh", shiftId)));
        Assert.True(await f.Scalar<bool>("SELECT custody_authority_distinct FROM sales_shift_attendance_link WHERE branch_id=@b AND shift_id=@sh", ("sh", shiftId)));

        // Clocking out of attendance does NOT close the cashier drawer shift (distinct lifecycle!)
        await f.Sql("UPDATE platform_attendance SET clock_out=now(), version=1 WHERE branch_id=@b AND attendance_id=@aid", ("aid", cashierAtt));
        Assert.Equal("Open", await f.Scalar<string>("SELECT state FROM sales_shift WHERE branch_id=@b AND shift_id=@sh", ("sh", shiftId)));
    }
}
#endif
