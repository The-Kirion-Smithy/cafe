-- W02 procurement proposal for W04 review. NOT an applied migration.
-- Bounded one-line PR/PO, partial RR, one matched invoice per accepted positive-value RR,
-- partial settlement against one AP/AR document; AR origin is not enabled here.
CREATE TABLE erp_party(
 branch_id uuid NOT NULL REFERENCES branches("Id"), party_id uuid NOT NULL,
 name text NOT NULL, supplier boolean NOT NULL, customer boolean NOT NULL, active boolean NOT NULL,
 PRIMARY KEY(branch_id,party_id), CHECK(supplier OR customer));
CREATE TABLE erp_purchase_request(
 branch_id uuid NOT NULL,request_id uuid NOT NULL,supplier_id uuid NOT NULL,location_id uuid NOT NULL,item_id uuid NOT NULL,
 quantity numeric(24,6) NOT NULL CHECK(quantity>0),ceiling_centavos bigint NOT NULL CHECK(ceiling_centavos>0),
 requested_by uuid NOT NULL, state text NOT NULL CHECK(state IN ('requested','approved','ordered')),
 version bigint NOT NULL CHECK(version>=0),source_id uuid NOT NULL,created_at timestamptz NOT NULL,
 approved_by uuid,approval_source uuid,approved_at timestamptz,
 PRIMARY KEY(branch_id,request_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,approval_source),
 FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party,
 FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
 FOREIGN KEY(branch_id,requested_by) REFERENCES branch_members("BranchId","ActorId"),
 FOREIGN KEY(branch_id,approved_by) REFERENCES branch_members("BranchId","ActorId"),
 CHECK((state='requested')=(approved_by IS NULL)),CHECK((approved_by IS NULL)=(approval_source IS NULL)),
 CHECK((approved_by IS NULL)=(approved_at IS NULL)),CHECK(approved_by IS NULL OR approved_by<>requested_by));
CREATE TABLE erp_purchase_order(
 branch_id uuid NOT NULL,order_id uuid NOT NULL,request_id uuid NOT NULL,supplier_id uuid NOT NULL,
 location_id uuid NOT NULL,item_id uuid NOT NULL,ordered_qty numeric(24,6) NOT NULL CHECK(ordered_qty>0),
 total_centavos bigint NOT NULL CHECK(total_centavos>0),received_qty numeric(24,6) NOT NULL,
 received_centavos bigint NOT NULL,version bigint NOT NULL CHECK(version>=0),source_id uuid NOT NULL,
 actor uuid NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,order_id),UNIQUE(branch_id,request_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,order_id,supplier_id),
 FOREIGN KEY(branch_id,request_id) REFERENCES erp_purchase_request,FOREIGN KEY(branch_id,supplier_id) REFERENCES erp_party,
 FOREIGN KEY(branch_id,location_id,item_id) REFERENCES erp_stock_balance,
 CHECK(received_qty BETWEEN 0 AND ordered_qty),CHECK(received_centavos BETWEEN 0 AND total_centavos),
 CHECK(received_qty<>ordered_qty OR received_centavos=total_centavos));
CREATE TABLE erp_receiving_report(
 branch_id uuid NOT NULL,receipt_id uuid NOT NULL,order_id uuid NOT NULL,supplier_id uuid NOT NULL,
 quantity numeric(24,6) NOT NULL CHECK(quantity>0),cost_centavos bigint NOT NULL CHECK(cost_centavos>=0),
 movement_id uuid NOT NULL,source_id uuid NOT NULL,actor uuid NOT NULL,business_date date NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,receipt_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,movement_id),UNIQUE(branch_id,receipt_id,supplier_id),
 FOREIGN KEY(branch_id,order_id,supplier_id) REFERENCES erp_purchase_order(branch_id,order_id,supplier_id),
 FOREIGN KEY(branch_id,movement_id) REFERENCES erp_stock_movement);
CREATE TABLE erp_open_document(
 branch_id uuid NOT NULL,document_id uuid NOT NULL,party_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN ('AP','AR')),
 principal_centavos bigint NOT NULL CHECK(principal_centavos>0),outstanding_centavos bigint NOT NULL,
 version bigint NOT NULL CHECK(version>=0),source_id uuid NOT NULL,journal_id uuid NOT NULL,business_date date NOT NULL,created_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,document_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,journal_id),
 UNIQUE(branch_id,document_id,party_id,kind),UNIQUE(branch_id,document_id,party_id),
 FOREIGN KEY(branch_id,party_id) REFERENCES erp_party,FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal,
 CHECK(outstanding_centavos BETWEEN 0 AND principal_centavos));
CREATE TABLE erp_supplier_invoice(
 branch_id uuid NOT NULL,invoice_id uuid NOT NULL,receipt_id uuid NOT NULL,supplier_id uuid NOT NULL,
 normalized_reference text NOT NULL CHECK(length(normalized_reference) BETWEEN 1 AND 128),
 PRIMARY KEY(branch_id,invoice_id),UNIQUE(branch_id,receipt_id),UNIQUE(branch_id,supplier_id,normalized_reference),
 FOREIGN KEY(branch_id,invoice_id,supplier_id) REFERENCES erp_open_document(branch_id,document_id,party_id),
 FOREIGN KEY(branch_id,receipt_id,supplier_id) REFERENCES erp_receiving_report(branch_id,receipt_id,supplier_id));
CREATE TABLE erp_settlement_allocation(
 branch_id uuid NOT NULL,allocation_id uuid NOT NULL,document_id uuid NOT NULL,party_id uuid NOT NULL,kind text NOT NULL,
 amount_centavos bigint NOT NULL CHECK(amount_centavos>0),source_id uuid NOT NULL,journal_id uuid NOT NULL,
 actor uuid NOT NULL,actual_paid_date date NOT NULL,recorded_at timestamptz NOT NULL,
 PRIMARY KEY(branch_id,allocation_id),UNIQUE(branch_id,source_id),UNIQUE(branch_id,journal_id),
 FOREIGN KEY(branch_id,document_id,party_id,kind) REFERENCES erp_open_document(branch_id,document_id,party_id,kind),
 FOREIGN KEY(branch_id,journal_id) REFERENCES erp_journal);
-- W04 review required: immutable RR/invoice/allocation rows; deferred PO/RR totals and
-- document allocation totals, approved mapping/control accounts, PR/PO link equality,
-- actor/member FKs, update guards for mutable counters, no direct AR origination.
-- Do not enable procurement/AP/AR until all these are implemented and qualified.
