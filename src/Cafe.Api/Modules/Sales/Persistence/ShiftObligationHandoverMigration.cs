#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Sales;

[DbContext(typeof(CafeDbContext))]
[Migration("20261205003300_ShiftObligationHandover")]
public sealed class ShiftObligationHandoverMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- R04-D06 / R04-D10: Non-expense shift obligation handover (ParkedDraft, TableOccupancy, PendingEvidenceReview)
        CREATE TABLE sales_shift_obligation_handover (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          handover_id uuid NOT NULL,
          obligation_kind text NOT NULL CHECK(obligation_kind IN ('ParkedDraft','TableOccupancy','PendingEvidenceReview')),
          obligation_ref_id uuid NOT NULL,
          origin_shift_id uuid NOT NULL,
          origin_cashier_id uuid NOT NULL,
          origin_business_date date NOT NULL,
          successor_shift_id uuid NULL,
          assumed_by uuid NULL,
          assumed_at timestamptz NULL,
          state text NOT NULL CHECK(state IN ('PendingAssumption','Assumed','Resolved')),
          notes text NOT NULL CHECK(length(trim(notes)) BETWEEN 1 AND 300),
          created_by uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, handover_id),
          FOREIGN KEY(branch_id, origin_shift_id) REFERENCES sales_shift(branch_id, shift_id),
          FOREIGN KEY(branch_id, successor_shift_id) REFERENCES sales_shift(branch_id, shift_id),
          FOREIGN KEY(branch_id, origin_cashier_id) REFERENCES branch_members("BranchId", "ActorId"),
          FOREIGN KEY(branch_id, created_by) REFERENCES branch_members("BranchId", "ActorId"),
          FOREIGN KEY(branch_id, assumed_by) REFERENCES branch_members("BranchId", "ActorId"),
          CHECK(successor_shift_id IS NULL OR successor_shift_id <> origin_shift_id),
          CHECK((state = 'PendingAssumption' AND successor_shift_id IS NULL AND assumed_by IS NULL)
             OR (state IN ('Assumed','Resolved') AND successor_shift_id IS NOT NULL AND assumed_by IS NOT NULL))
        );
        CREATE UNIQUE INDEX sales_shift_obligation_active_uq
          ON sales_shift_obligation_handover(branch_id, obligation_kind, obligation_ref_id)
          WHERE state = 'PendingAssumption';
        CREATE INDEX sales_shift_obligation_state_idx
          ON sales_shift_obligation_handover(branch_id, state, origin_business_date);
        """);

    protected override void Down(MigrationBuilder m) =>
        m.Sql("DROP TABLE IF EXISTS sales_shift_obligation_handover;");
}
#endif
