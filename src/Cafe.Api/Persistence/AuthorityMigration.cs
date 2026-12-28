using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000200_Authority")]
public sealed class AuthorityMigration : Migration
{
 protected override void Up(MigrationBuilder m) => m.Sql("""
 CREATE TABLE branches ("Id" uuid PRIMARY KEY);
 CREATE TABLE branch_members ("BranchId" uuid NOT NULL REFERENCES branches("Id"), "ActorId" uuid NOT NULL, "Enabled" boolean NOT NULL, PRIMARY KEY("BranchId","ActorId"));
 -- No legacy data exists in dispatch baseline; refuse ambiguous migration of existing synthetic/prequalification rows.
 ALTER TABLE branch_grants ADD FOREIGN KEY ("BranchId","ActorId") REFERENCES branch_members("BranchId","ActorId");
 ALTER TABLE branch_features ADD FOREIGN KEY ("BranchId") REFERENCES branches("Id");
 ALTER TABLE audit_entries ADD FOREIGN KEY ("BranchId") REFERENCES branches("Id");
 ALTER TABLE outbox ADD FOREIGN KEY ("BranchId") REFERENCES branches("Id");
 ALTER TABLE branch_sequences ADD FOREIGN KEY (branch_id) REFERENCES branches("Id");
 ALTER TABLE mutation_receipts ADD COLUMN "ActorId" uuid NOT NULL, ADD COLUMN "Resource" text NOT NULL, ADD COLUMN "SourceId" uuid NOT NULL;
 ALTER TABLE mutation_receipts ADD FOREIGN KEY ("BranchId") REFERENCES branches("Id");
 ALTER TABLE mutation_receipts ADD UNIQUE ("BranchId","Operation","SourceId");
 CREATE TRIGGER audit_no_truncate BEFORE TRUNCATE ON audit_entries FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore a verified backup.");
}
