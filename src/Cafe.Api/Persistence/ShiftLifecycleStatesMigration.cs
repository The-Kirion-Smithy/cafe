using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Persistence;

[DbContext(typeof(CafeDbContext))]
[Migration("20261229000100_ShiftLifecycleStates")]
public sealed class ShiftLifecycleStatesMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
    ALTER TABLE sales_shift DROP CONSTRAINT sales_shift_state_check;
    ALTER TABLE sales_shift
      ADD CONSTRAINT sales_shift_state_check
      CHECK(state IN ('Open','Paused','ClosingBlindCount','Counted','ClosingAuthorization','Closed'));

    ALTER TABLE sales_shift
      ADD COLUMN pause_reason text NULL CHECK(pause_reason IS NULL OR length(trim(pause_reason)) BETWEEN 1 AND 200),
      ADD COLUMN paused_at timestamptz NULL,
      ADD COLUMN close_reason text NULL CHECK(close_reason IS NULL OR length(trim(close_reason)) BETWEEN 1 AND 200),
      ADD COLUMN close_initiated_at timestamptz NULL,
      ADD COLUMN variance_note text NULL CHECK(variance_note IS NULL OR length(trim(variance_note)) BETWEEN 1 AND 500),
      ADD COLUMN variance_requested_at timestamptz NULL;

    ALTER TABLE sales_shift
      ADD CONSTRAINT sales_shift_paused_fields_check
      CHECK((state='Paused')=(pause_reason IS NOT NULL AND paused_at IS NOT NULL));

    ALTER TABLE sales_shift
      ADD CONSTRAINT sales_shift_closing_auth_note_check
      CHECK(state<>'ClosingAuthorization' OR (variance_note IS NOT NULL AND variance_requested_at IS NOT NULL));
    """);

    protected override void Down(MigrationBuilder m) =>
        throw new NotSupportedException("Restore a verified backup.");
}
