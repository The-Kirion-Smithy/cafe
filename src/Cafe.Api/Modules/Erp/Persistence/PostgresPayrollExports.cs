using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Cafe.Api.Platform;

namespace Cafe.Api.Modules.Erp;

// R04-D34: External payroll working-hour export (CSV & XLSX) — NO internal payroll calculation, tax, or disbursement
public sealed record PayrollWorkingHoursRow(
    Guid EmployeeId, string EmployeeCode, string DisplayName, bool Active,
    int CompletedPunchCount, int OpenPunchCount, int ApprovedCorrectionCount,
    decimal ScheduledHours, decimal WorkedHours, decimal VarianceHours);

public sealed record PayrollWorkingHoursReport(
    DateOnly From, DateOnly Through, bool PayrollCalculationPerformed, string Disclaimer,
    decimal TotalScheduledHours, decimal TotalWorkedHours, int TotalOpenPunches,
    IReadOnlyList<PayrollWorkingHoursRow> Employees);

public sealed record PayrollExportArtifact(string FileName, string ContentType, byte[] Bytes);

public sealed partial class PostgresErpTransactions
{
    private const string ExternalPayrollDisclaimer = "EXTERNAL PAYROLL EXPORT ONLY — ATTENDANCE AND WORKING HOURS ONLY; NO INTERNAL PAYROLL CALCULATION, TAX WITHHOLDING, OR DISBURSEMENT PERFORMED (R04-D34).";

    public async Task<PayrollWorkingHoursReport> PayrollWorkingHoursAsync(PlatformWork w, DateOnly from, DateOnly through, CancellationToken ct)
    {
        StandardAccountingEnabled();
        if (w.Scope.Feature != "erp" || w.Scope.Action is not ("finance_read" or "journal_read" or "approve_finance"))
            throw new UnauthorizedAccessException();
        ReportDates(from, through);

        var rows = await new Sql(w, ct).Read("""
            WITH effective_att AS (
              SELECT a.employee_id, a.attendance_id,
                COALESCE(c.proposed_in, a.clock_in) AS eff_in,
                COALESCE(c.proposed_out, a.clock_out) AS eff_out,
                (d.correction_id IS NOT NULL) AS corrected
              FROM platform_attendance a
              LEFT JOIN platform_attendance_decision d ON d.branch_id=a.branch_id AND d.attendance_id=a.attendance_id AND d.approved
              LEFT JOIN platform_attendance_correction c ON c.branch_id=d.branch_id AND c.correction_id=d.correction_id
              WHERE a.branch_id=@branch
                AND (COALESCE(c.proposed_in, a.clock_in) AT TIME ZONE 'Asia/Manila')::date BETWEEN @from AND @through
            ),
            att_agg AS (
              SELECT employee_id,
                count(*) FILTER (WHERE eff_out IS NOT NULL)::int AS completed_cnt,
                count(*) FILTER (WHERE eff_out IS NULL)::int AS open_cnt,
                count(*) FILTER (WHERE corrected)::int AS corrected_cnt,
                COALESCE(sum(EXTRACT(EPOCH FROM (eff_out - eff_in)) / 3600.0) FILTER (WHERE eff_out IS NOT NULL), 0)::numeric(18,4) AS worked_hrs
              FROM effective_att
              GROUP BY employee_id
            ),
            roster_agg AS (
              SELECT employee_id,
                COALESCE(sum(EXTRACT(EPOCH FROM (ends_at - starts_at)) / 3600.0), 0)::numeric(18,4) AS sched_hrs
              FROM platform_roster
              WHERE branch_id=@branch AND NOT cancelled
                AND (starts_at AT TIME ZONE 'Asia/Manila')::date BETWEEN @from AND @through
              GROUP BY employee_id
            )
            SELECT e.employee_id, e.employee_code, e.display_name, e.active,
              COALESCE(a.completed_cnt, 0), COALESCE(a.open_cnt, 0), COALESCE(a.corrected_cnt, 0),
              COALESCE(r.sched_hrs, 0), COALESCE(a.worked_hrs, 0)
            FROM platform_employee e
            LEFT JOIN att_agg a ON a.employee_id=e.employee_id
            LEFT JOIN roster_agg r ON r.employee_id=e.employee_id
            WHERE e.branch_id=@branch
            ORDER BY e.employee_code ASC, e.employee_id ASC
            """,
            r =>
            {
                var sched = decimal.Round(r.GetDecimal(7), 2, MidpointRounding.AwayFromZero);
                var worked = decimal.Round(r.GetDecimal(8), 2, MidpointRounding.AwayFromZero);
                return new PayrollWorkingHoursRow(
                    r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3),
                    r.GetInt32(4), r.GetInt32(5), r.GetInt32(6),
                    sched, worked, decimal.Round(worked - sched, 2, MidpointRounding.AwayFromZero));
            },
            ("from", from), ("through", through));

        return new PayrollWorkingHoursReport(
            from, through, PayrollCalculationPerformed: false, ExternalPayrollDisclaimer,
            decimal.Round(rows.Sum(x => x.ScheduledHours), 2),
            decimal.Round(rows.Sum(x => x.WorkedHours), 2),
            rows.Sum(x => x.OpenPunchCount),
            rows);
    }

    public async Task<PayrollExportArtifact> ExportPayrollWorkingHoursCsvAsync(PlatformWork w, DateOnly from, DateOnly through, CancellationToken ct)
    {
        var report = await PayrollWorkingHoursAsync(w, from, through, ct);
        var sb = new StringBuilder();
        static string Csv(string raw)
        {
            var safe = DigitalReportRenderer.SanitizeSpreadsheetText(raw);
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }
        sb.AppendLine(Csv(report.Disclaimer));
        sb.AppendLine($"Period,{from:yyyy-MM-dd},{through:yyyy-MM-dd},PayrollCalculationPerformed,false");
        sb.AppendLine("EmployeeCode,DisplayName,Active,CompletedPunches,OpenPunches,ApprovedCorrections,ScheduledHours,WorkedHours,VarianceHours");
        foreach (var e in report.Employees)
        {
            sb.Append(Csv(e.EmployeeCode)).Append(',')
              .Append(Csv(e.DisplayName)).Append(',')
              .Append(e.Active ? "true" : "false").Append(',')
              .Append(e.CompletedPunchCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(e.OpenPunchCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(e.ApprovedCorrectionCount.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(e.ScheduledHours.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
              .Append(e.WorkedHours.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
              .Append(e.VarianceHours.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine();
        }
        var bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
        return new PayrollExportArtifact($"payroll-hours-{from:yyyyMMdd}-{through:yyyyMMdd}.csv", "text/csv; charset=utf-8", bytes);
    }

    public async Task<PayrollExportArtifact> ExportPayrollWorkingHoursXlsxAsync(PlatformWork w, DateOnly from, DateOnly through, CancellationToken ct)
    {
        var report = await PayrollWorkingHoursAsync(w, from, through, ct);
        var headers = new[] { "Employee Code", "Display Name", "Active", "Completed Punches", "Open Punches", "Approved Corrections", "Scheduled Hours", "Worked Hours", "Variance Hours" };
        var rows = report.Employees.Select(e => (IReadOnlyList<ReportCell>)new[]
        {
            new ReportCell(e.EmployeeCode),
            new ReportCell(e.DisplayName),
            new ReportCell(e.Active ? "Active" : "Inactive"),
            new ReportCell(e.CompletedPunchCount),
            new ReportCell(e.OpenPunchCount),
            new ReportCell(e.ApprovedCorrectionCount),
            new ReportCell(e.ScheduledHours.ToString("0.00", CultureInfo.InvariantCulture)),
            new ReportCell(e.WorkedHours.ToString("0.00", CultureInfo.InvariantCulture)),
            new ReportCell(e.VarianceHours.ToString("0.00", CultureInfo.InvariantCulture))
        }).ToArray();
        var metadata = new[]
        {
            report.Disclaimer,
            $"Period: {from:yyyy-MM-dd} through {through:yyyy-MM-dd} (Asia/Manila)",
            $"Total Scheduled Hours: {report.TotalScheduledHours:0.00} | Total Worked Hours: {report.TotalWorkedHours:0.00} | Unclosed Punches: {report.TotalOpenPunches}"
        };
        var bytes = DigitalReportRenderer.RenderXlsx("Payroll Working Hours", metadata, headers, rows,
            "Attendance and working-hour export for external payroll processing only. Approved attendance corrections are reflected; unclosed punches are excluded from worked hours and flagged separately.");
        return new PayrollExportArtifact($"payroll-hours-{from:yyyyMMdd}-{through:yyyyMMdd}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", bytes);
    }
}
