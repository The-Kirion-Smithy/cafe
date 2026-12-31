using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Persistence;

[DbContext(typeof(CafeDbContext))]
[Migration("20261231000100_ItemClassificationAndCogsFix")]
public sealed class ItemClassificationAndCogsFixMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
    ALTER TABLE erp_item
      ADD COLUMN category text NULL CHECK(category IS NULL OR length(trim(category)) BETWEEN 1 AND 80),
      ADD COLUMN item_type text NOT NULL DEFAULT 'ingredient' CHECK(item_type IN ('ingredient','packaged_retail','packaging','supply')),
      ADD COLUMN brand text NULL CHECK(brand IS NULL OR length(trim(brand)) BETWEEN 1 AND 80);

    UPDATE erp_account
      SET classification = 'cost_of_goods'
      WHERE code = '5000-COST-OF-GOODS-SOLD'
        AND control_mapping = 'cost_of_goods'
        AND classification = 'expense';
    """);

    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore verified backup.");
}
