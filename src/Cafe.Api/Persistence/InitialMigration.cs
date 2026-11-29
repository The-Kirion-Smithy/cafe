using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000100_Platform")]
public sealed class InitialMigration : Migration
{
 protected override void Up(MigrationBuilder m) => m.Sql("""
 CREATE TABLE sessions ("Id" uuid PRIMARY KEY, "ActorId" uuid NOT NULL, "TokenDigest" text NOT NULL UNIQUE, "ExpiresAt" timestamptz NOT NULL, "Revoked" boolean NOT NULL);
 CREATE TABLE branch_grants ("Id" uuid PRIMARY KEY, "ActorId" uuid NOT NULL, "BranchId" uuid NOT NULL, "Feature" text NOT NULL, "Action" text NOT NULL, UNIQUE("ActorId","BranchId","Feature","Action"));
 CREATE TABLE branch_features ("BranchId" uuid NOT NULL, "Feature" text NOT NULL, "Enabled" boolean NOT NULL, PRIMARY KEY("BranchId","Feature"));
 CREATE TABLE audit_entries ("Id" uuid PRIMARY KEY, "ActorId" uuid NOT NULL, "BranchId" uuid NOT NULL, "Feature" text NOT NULL, "Action" text NOT NULL, "Entity" text NOT NULL, "EntityId" text NOT NULL, "Reason" text NOT NULL, "Correlation" text NOT NULL, "OccurredAt" timestamptz NOT NULL);
 CREATE FUNCTION prevent_audit_mutation() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'Audit rows are immutable'; END; $$;
 CREATE TRIGGER audit_immutable BEFORE UPDATE OR DELETE ON audit_entries FOR EACH ROW EXECUTE FUNCTION prevent_audit_mutation();
 CREATE TABLE branch_sequences (branch_id uuid PRIMARY KEY, last_sequence bigint NOT NULL CHECK(last_sequence >= 0));
 CREATE TABLE outbox ("Id" uuid PRIMARY KEY, "BranchId" uuid NOT NULL, "Sequence" bigint NOT NULL CHECK("Sequence" > 0), "Type" text NOT NULL, "Payload" text NOT NULL, "OccurredAt" timestamptz NOT NULL, UNIQUE("BranchId","Sequence"));
 CREATE TABLE mutation_receipts ("BranchId" uuid NOT NULL, "Operation" text NOT NULL, "Key" text NOT NULL, "Digest" text NOT NULL, "Result" text NOT NULL, PRIMARY KEY("BranchId","Operation","Key"));
 """);
 protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore a verified backup instead of destructive downgrade.");
}
