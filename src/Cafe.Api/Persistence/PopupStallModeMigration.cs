using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cafe.Api.Persistence;

[DbContext(typeof(CafeDbContext))]
[Migration("20261231000200_PopupStallMode")]
public sealed class PopupStallModeMigration : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
    ALTER TABLE erp_location
      ADD COLUMN location_kind text NOT NULL DEFAULT 'store'
        CHECK (location_kind IN ('store','stockroom','popup_stall'));

    ALTER TABLE sales_register
      ADD COLUMN operating_mode text NOT NULL DEFAULT 'Store'
        CHECK (operating_mode IN ('Store','PopUp')),
      ADD COLUMN stock_location_id uuid NULL,
      ADD COLUMN fulfillment_style text NOT NULL DEFAULT 'KitchenBoard'
        CHECK (fulfillment_style IN ('KitchenBoard','DirectCounter')),
      ADD CONSTRAINT sales_register_stock_location_fk
        FOREIGN KEY (branch_id, stock_location_id) REFERENCES erp_location(branch_id, location_id),
      ADD CONSTRAINT sales_register_popup_location_check
        CHECK (operating_mode <> 'PopUp' OR stock_location_id IS NOT NULL);

    CREATE TABLE sales_popup_stall (
      branch_id uuid NOT NULL,
      stall_id uuid NOT NULL,
      name text NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 120),
      venue text NOT NULL DEFAULT '' CHECK (length(trim(venue)) <= 160),
      starts_on date NOT NULL,
      ends_on date NOT NULL CHECK (ends_on >= starts_on),
      status text NOT NULL CHECK (status IN ('Draft','Active','Closed')),
      location_id uuid NOT NULL,
      drawer_id uuid NOT NULL,
      terminal_id uuid NOT NULL,
      menu_variant_ids jsonb NULL,
      notes text NOT NULL DEFAULT '' CHECK (length(trim(notes)) <= 500),
      created_by uuid NOT NULL,
      created_at timestamptz NOT NULL DEFAULT now(),
      closed_at timestamptz NULL,
      version bigint NOT NULL DEFAULT 0 CHECK (version >= 0),
      PRIMARY KEY (branch_id, stall_id),
      UNIQUE (branch_id, location_id),
      UNIQUE (branch_id, drawer_id),
      FOREIGN KEY (branch_id) REFERENCES branches("Id"),
      FOREIGN KEY (branch_id, location_id) REFERENCES erp_location(branch_id, location_id),
      FOREIGN KEY (branch_id, drawer_id, terminal_id) REFERENCES sales_register(branch_id, drawer_id, terminal_id)
    );

    CREATE TABLE sales_popup_stall_transfer (
      branch_id uuid NOT NULL,
      transfer_id uuid NOT NULL,
      stall_id uuid NOT NULL,
      direction text NOT NULL CHECK (direction IN ('load','return')),
      source_location_id uuid NOT NULL,
      destination_location_id uuid NOT NULL,
      line_count integer NOT NULL CHECK (line_count > 0),
      transfer_cost_centavos bigint NOT NULL CHECK (transfer_cost_centavos >= 0),
      waste_cost_centavos bigint NOT NULL DEFAULT 0 CHECK (waste_cost_centavos >= 0),
      transfer_journal_id uuid NULL,
      waste_journal_id uuid NULL,
      business_date date NOT NULL,
      reason text NOT NULL CHECK (length(trim(reason)) BETWEEN 1 AND 500),
      actor uuid NOT NULL,
      created_at timestamptz NOT NULL DEFAULT now(),
      PRIMARY KEY (branch_id, transfer_id),
      FOREIGN KEY (branch_id, stall_id) REFERENCES sales_popup_stall(branch_id, stall_id),
      FOREIGN KEY (branch_id, source_location_id) REFERENCES erp_location(branch_id, location_id),
      FOREIGN KEY (branch_id, destination_location_id) REFERENCES erp_location(branch_id, location_id)
    );

    DO $$ DECLARE c record; BEGIN
      FOR c IN SELECT conname FROM pg_constraint
        WHERE conrelid='erp_stock_movement'::regclass AND contype='c'
          AND pg_get_constraintdef(oid) LIKE '%effect_kind%transfer_out%transfer_in%supplier_return%'
      LOOP
        EXECUTE 'ALTER TABLE erp_stock_movement DROP CONSTRAINT '||quote_ident(c.conname);
      END LOOP;
    END $$;

    ALTER TABLE erp_stock_movement
      ADD CHECK (effect_kind IN (
        'receive','reserve','consume','release','return',
        'count','waste','transfer_out','transfer_in','supplier_return',
        'popup_load_out','popup_load_in','popup_return_out','popup_return_in','popup_waste'
      ));
    """);

    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Restore verified backup.");
}
