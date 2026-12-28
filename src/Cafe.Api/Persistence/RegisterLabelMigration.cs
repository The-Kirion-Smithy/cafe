using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Cafe.Api.Persistence;
[DbContext(typeof(CafeDbContext))]
[Migration("20261130001800_RegisterLabel")]
public sealed class RegisterLabelMigration:Migration
{
 protected override void Up(MigrationBuilder m)=>m.Sql("""
 ALTER TABLE sales_register ADD COLUMN label text CHECK(label IS NULL OR length(trim(label)) BETWEEN 1 AND 100);
 """);
 protected override void Down(MigrationBuilder m)=>throw new NotSupportedException("Restore verified backup.");
}
