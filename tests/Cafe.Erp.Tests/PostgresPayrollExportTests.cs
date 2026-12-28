#if ERP_PLATFORM && CAFE_PURCHASING_UNITS
using System.IO.Compression;
using System.Text;
using Cafe.Api.Modules.Erp;
using Xunit;
namespace Cafe.Erp.Tests;

public sealed partial class PostgresErpTests
{
    [Fact]
    public async Task External_payroll_working_hours_reflects_approved_corrections_flags_open_punches_and_exports_csv_xlsx()
    {
        await using var f = await Fixture.Create(); await f.SeedParties();
        var empActor = Id(); var empId = Id(); var att1 = Id(); var att2 = Id(); var attOpen = Id(); var corrId = Id(); var rosterId = Id();

        await f.Run("INSERT INTO named_users(\"Id\",\"Username\",\"DisplayName\",\"PasswordHash\",\"IsOwner\") VALUES(@a,'barista1-'||@a::text,'Barista One','h',false)", ("a", empActor));
        await f.Run("INSERT INTO branch_members(\"BranchId\",\"ActorId\",\"Enabled\") VALUES(@b,@a,true)", ("a", empActor));
        await f.Run("INSERT INTO platform_employee(branch_id,employee_id,actor_id,employee_code,display_name,active,version) VALUES(@b,@eid,@a,'EMP-001','Barista One',true,0)",
            ("eid", empId), ("a", empActor));
        // Scheduled 8.00 hours on 2026-11-10 (08:00..16:00 Manila)
        await f.Run("INSERT INTO platform_roster(branch_id,roster_id,employee_id,starts_at,ends_at,cancelled,version) VALUES(@b,@rid,@eid,TIMESTAMPTZ '2026-11-10 08:00:00+08',TIMESTAMPTZ '2026-11-10 16:00:00+08',false,0)",
            ("rid", rosterId), ("eid", empId));
        // Punch 1: 4 hours (08:00..12:00 Manila)
        await f.Run("INSERT INTO platform_attendance(branch_id,attendance_id,employee_id,clock_in,clock_out,version) VALUES(@b,@aid,@eid,TIMESTAMPTZ '2026-11-10 08:00:00+08',TIMESTAMPTZ '2026-11-10 12:00:00+08',1)",
            ("aid", att1), ("eid", empId));
        // Punch 2: originally 13:00..15:00 (2h), but approved correction sets 13:00..17:30 (4.5h) -> total worked = 8.50h!
        await f.Run("INSERT INTO platform_attendance(branch_id,attendance_id,employee_id,clock_in,clock_out,version) VALUES(@b,@aid,@eid,TIMESTAMPTZ '2026-11-10 13:00:00+08',TIMESTAMPTZ '2026-11-10 15:00:00+08',1)",
            ("aid", att2), ("eid", empId));
        await f.Run("INSERT INTO platform_attendance_correction(branch_id,correction_id,attendance_id,requested_by,proposed_in,proposed_out,reason,created_at) VALUES(@b,@cid,@aid,@a,TIMESTAMPTZ '2026-11-10 13:00:00+08',TIMESTAMPTZ '2026-11-10 17:30:00+08','Forgot to clock out after closing tasks',now())",
            ("cid", corrId), ("aid", att2), ("a", empActor));
        await f.Run("INSERT INTO platform_attendance_decision(branch_id,correction_id,attendance_id,approved_by,approved,reason,decided_at) VALUES(@b,@cid,@aid,@mgr,true,'Verified CCTV',now())",
            ("cid", corrId), ("aid", att2), ("mgr", f.Manager));
        // Open punch on 2026-11-11 (unclosed -> excluded from worked hours, flagged in OpenPunchCount)
        await f.Run("INSERT INTO platform_attendance(branch_id,attendance_id,employee_id,clock_in,clock_out,version) VALUES(@b,@aid,@eid,TIMESTAMPTZ '2026-11-11 08:00:00+08',NULL,0)",
            ("aid", attOpen), ("eid", empId));

        var report = await f.Tx("erp", (w, t) => f.Service.PayrollWorkingHoursAsync(w, new(2026, 11, 1), new(2026, 11, 30), t), "finance_read");
        Assert.False(report.PayrollCalculationPerformed);
        Assert.Contains("EXTERNAL PAYROLL EXPORT ONLY", report.Disclaimer);
        var row = Assert.Single(report.Employees);
        Assert.Equal("EMP-001", row.EmployeeCode);
        Assert.Equal(2, row.CompletedPunchCount);
        Assert.Equal(1, row.OpenPunchCount);
        Assert.Equal(1, row.ApprovedCorrectionCount);
        Assert.Equal(8.00m, row.ScheduledHours);
        Assert.Equal(8.50m, row.WorkedHours);
        Assert.Equal(0.50m, row.VarianceHours);

        var csv = await f.Tx("erp", (w, t) => f.Service.ExportPayrollWorkingHoursCsvAsync(w, new(2026, 11, 1), new(2026, 11, 30), t), "finance_read");
        var csvText = Encoding.UTF8.GetString(csv.Bytes);
        Assert.Contains("PayrollCalculationPerformed,false", csvText);
        Assert.Contains("EMP-001", csvText);
        Assert.Contains("8.50", csvText);

        var xlsx = await f.Tx("erp", (w, t) => f.Service.ExportPayrollWorkingHoursXlsxAsync(w, new(2026, 11, 1), new(2026, 11, 30), t), "finance_read");
        using var zip = new ZipArchive(new MemoryStream(xlsx.Bytes), ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var sheetXml = await reader.ReadToEndAsync();
        Assert.Contains("EMP-001", sheetXml);
        Assert.Contains("8.50", sheetXml);
    }
}
#endif
