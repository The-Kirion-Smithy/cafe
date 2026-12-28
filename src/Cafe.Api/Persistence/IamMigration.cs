using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130000600_Iam")]
public sealed class IamMigration : Migration
{
 protected override void Up(MigrationBuilder m) => m.Sql("""
 CREATE TABLE named_users ("Id" uuid PRIMARY KEY,"Username" text NOT NULL UNIQUE,"DisplayName" text NOT NULL,"PasswordHash" text NOT NULL,"IsOwner" boolean NOT NULL);
 CREATE UNIQUE INDEX named_single_owner ON named_users("IsOwner") WHERE "IsOwner";
 CREATE TABLE branch_profiles ("BranchId" uuid PRIMARY KEY REFERENCES branches("Id"),"Name" text NOT NULL);
 CREATE TABLE branch_roles ("BranchId" uuid NOT NULL REFERENCES branches("Id"),"RoleId" uuid NOT NULL,"Name" text NOT NULL, PRIMARY KEY("BranchId","RoleId"), UNIQUE("BranchId","Name"));
 CREATE TABLE role_permissions ("BranchId" uuid NOT NULL,"RoleId" uuid NOT NULL,"Feature" text NOT NULL,"Action" text NOT NULL, PRIMARY KEY("BranchId","RoleId","Feature","Action"), FOREIGN KEY("BranchId","RoleId") REFERENCES branch_roles);
 CREATE TABLE role_assignments ("BranchId" uuid NOT NULL,"ActorId" uuid NOT NULL REFERENCES named_users("Id"),"RoleId" uuid NOT NULL,PRIMARY KEY("BranchId","ActorId"),FOREIGN KEY("BranchId","ActorId") REFERENCES branch_members,FOREIGN KEY("BranchId","RoleId") REFERENCES branch_roles);
 CREATE FUNCTION protect_owner() RETURNS trigger LANGUAGE plpgsql AS $$
 BEGIN IF OLD."IsOwner" THEN RAISE EXCEPTION 'Owner account protected'; END IF; IF TG_OP='DELETE' THEN RETURN OLD; END IF; RETURN NEW; END; $$;
 CREATE TRIGGER owner_protected BEFORE UPDATE OR DELETE ON named_users FOR EACH ROW EXECUTE FUNCTION protect_owner();
 CREATE TRIGGER users_no_truncate BEFORE TRUNCATE ON named_users FOR EACH STATEMENT EXECUTE FUNCTION prevent_audit_mutation();
 """);
 protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore verified backup.");
}
