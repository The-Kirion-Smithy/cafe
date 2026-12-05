#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Erp;

[DbContext(typeof(CafeDbContext))]
[Migration("20261204002900_StandardAccountingAndMonthlyClose")]
public sealed class StandardAccountingAndMonthlyCloseMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        -- R04-D27: Fixed standard cafe chart of accounts & predefined posting rules provisioning log
        CREATE TABLE erp_standard_accounting_setup (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          setup_id uuid NOT NULL,
          template_version text NOT NULL CHECK(length(trim(template_version)) BETWEEN 1 AND 64),
          cpa_validated boolean NOT NULL DEFAULT false CHECK(NOT cpa_validated),
          validation_notice text NOT NULL CHECK(length(trim(validation_notice)) BETWEEN 1 AND 300),
          accounts_provisioned integer NOT NULL CHECK(accounts_provisioned >= 0),
          posting_maps_provisioned integer NOT NULL CHECK(posting_maps_provisioned >= 0),
          actor uuid NOT NULL,
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, setup_id),
          UNIQUE(branch_id, source_id)
        );
        CREATE TRIGGER erp_standard_accounting_setup_immutable BEFORE UPDATE OR DELETE ON erp_standard_accounting_setup FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_standard_accounting_setup_no_truncate BEFORE TRUNCATE ON erp_standard_accounting_setup FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();

        -- R04-D28: Monthly accounting period closure attestation (separate from daily shift close)
        CREATE TABLE erp_monthly_period_close (
          branch_id uuid NOT NULL REFERENCES branches("Id"),
          close_id uuid NOT NULL,
          period_id uuid NOT NULL,
          period_month text NOT NULL CHECK(period_month ~ '^[0-9]{4}-[0-9]{2}$'),
          start_date date NOT NULL,
          end_date date NOT NULL CHECK(end_date >= start_date),
          journal_count bigint NOT NULL CHECK(journal_count >= 0),
          total_debit_centavos numeric(24,0) NOT NULL CHECK(total_debit_centavos >= 0),
          total_credit_centavos numeric(24,0) NOT NULL CHECK(total_credit_centavos = total_debit_centavos),
          open_shift_count_at_close integer NOT NULL CHECK(open_shift_count_at_close >= 0),
          unsettled_clearing_centavos bigint NOT NULL DEFAULT 0,
          reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 1 AND 500),
          closed_by uuid NOT NULL,
          source_id uuid NOT NULL,
          closed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(branch_id, close_id),
          UNIQUE(branch_id, period_id),
          UNIQUE(branch_id, source_id),
          FOREIGN KEY(branch_id, period_id) REFERENCES erp_period(branch_id, period_id),
          FOREIGN KEY(branch_id, closed_by) REFERENCES branch_members("BranchId", "ActorId")
        );
        CREATE TRIGGER erp_monthly_period_close_immutable BEFORE UPDATE OR DELETE ON erp_monthly_period_close FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER erp_monthly_period_close_no_truncate BEFORE TRUNCATE ON erp_monthly_period_close FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("""
        LOCK TABLE erp_monthly_period_close, erp_standard_accounting_setup IN ACCESS EXCLUSIVE MODE;
        DO $$ BEGIN
          IF EXISTS(SELECT 1 FROM erp_monthly_period_close) OR EXISTS(SELECT 1 FROM erp_standard_accounting_setup) THEN
            RAISE EXCEPTION 'Standard accounting setup and monthly period close history must be preserved';
          END IF;
        END $$;
        DROP TABLE erp_monthly_period_close, erp_standard_accounting_setup;
        """);
}
#endif
