#if CAFE_QUALIFICATION_BUSINESS || CAFE_OPERATIONAL_BUSINESS
using Cafe.Api.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Modules.Sales;

[DbContext(typeof(CafeDbContext))]
[Migration("20261215000100_CreditPreparationProposal")]
public sealed class CreditPreparationProposalMigration : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE sales_credit_prep_proposal (
          branch_id uuid NOT NULL,
          proposal_id uuid NOT NULL,
          sale_id uuid NOT NULL,
          sale_version bigint NOT NULL,
          customer_id uuid NOT NULL,
          proposed_amount_centavos bigint NOT NULL CHECK (proposed_amount_centavos > 0),
          requested_by uuid NOT NULL,
          prior_proposal_id uuid NULL,
          reason text NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
          source_id uuid NOT NULL,
          created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY (branch_id, proposal_id),
          UNIQUE (branch_id, source_id),
          FOREIGN KEY (branch_id, sale_id) REFERENCES sales_order(branch_id, sale_id),
          FOREIGN KEY (branch_id, customer_id) REFERENCES erp_party(branch_id, party_id),
          FOREIGN KEY (branch_id, requested_by) REFERENCES branch_members("BranchId", "ActorId"),
          FOREIGN KEY (branch_id, prior_proposal_id) REFERENCES sales_credit_prep_proposal(branch_id, proposal_id)
        );
        CREATE UNIQUE INDEX credit_prep_proposal_successor
          ON sales_credit_prep_proposal(branch_id, sale_id, prior_proposal_id) NULLS NOT DISTINCT;
        CREATE TRIGGER credit_prep_proposal_immutable BEFORE UPDATE OR DELETE ON sales_credit_prep_proposal
          FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
        CREATE TRIGGER credit_prep_proposal_no_truncate BEFORE TRUNCATE ON sales_credit_prep_proposal
          FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
        ALTER TABLE sales_credit_prep_entitlement ADD COLUMN proposal_id uuid NULL;
        ALTER TABLE sales_credit_prep_entitlement ADD CONSTRAINT credit_prep_entitlement_proposal_fk
          FOREIGN KEY (branch_id, proposal_id) REFERENCES sales_credit_prep_proposal(branch_id, proposal_id);
        CREATE UNIQUE INDEX credit_prep_entitlement_proposal_use
          ON sales_credit_prep_entitlement(branch_id, proposal_id) WHERE proposal_id IS NOT NULL;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("Restore a verified backup; retain issued credit evidence.");
}
#endif
