--ALTER DATABASE caratflow SET timezone TO 'UTC';

-- 1. Master data, branches, users, parties, purities, daily rates, tax rules
CREATE SCHEMA IF NOT EXISTS core;
COMMENT ON SCHEMA core IS 'Master data: branches, users, parties, purities, units, daily rates, and settings.';

-- 2. Tagged jewelry pieces, stone/diamond components, bulk lots, trays/safes
CREATE SCHEMA IF NOT EXISTS inventory;
COMMENT ON SCHEMA inventory IS 'Physical stock: tagged pieces, stone components, bulk lots, trays, and stock movements.';

-- 3. Bullion/finished purchases, hallmarking dispatches, bhav-cut contracts
CREATE SCHEMA IF NOT EXISTS purchase;
COMMENT ON SCHEMA purchase IS 'Procurement: supplier purchases, approval inward, hallmarking dispatches, and rate fixing.';

-- 4. Counter billing, old-gold exchange, jangad/approval slips, returns
CREATE SCHEMA IF NOT EXISTS sales;
COMMENT ON SCHEMA sales IS 'Outward sales: GST invoices, old-gold exchanges, jangad slips, and sales returns.';

-- 5. Artisan issue/receive vouchers, wastage/touch rules, metal balances
CREATE SCHEMA IF NOT EXISTS labour;
COMMENT ON SCHEMA labour IS 'Manufacturing: labour issue/receive vouchers, wastage rules, and job work tracking.';

-- 6. Custom orders, repair tickets, gold saving schemes
CREATE SCHEMA IF NOT EXISTS orders;
COMMENT ON SCHEMA orders IS 'Customer commitments: custom orders, repair jobs, and monthly gold saving schemes.';

-- 7. Dual-balance double-entry bookkeeping (INR + Fine Metal)
CREATE SCHEMA IF NOT EXISTS ledger;
COMMENT ON SCHEMA ledger IS 'Accounting: chart of accounts, dual-balance vouchers (INR & fine metal), and rate-cut entries.';

-- 8. Immutable change history for weights, rates, and stock movements
CREATE SCHEMA IF NOT EXISTS audit;
COMMENT ON SCHEMA audit IS 'Compliance: immutable audit trail for high-value edits and stock changes.';

-- 9. Agentic workflows, tool logs, and human-in-the-loop approval staging
CREATE SCHEMA IF NOT EXISTS ai;
COMMENT ON SCHEMA ai IS 'Agentic layer: AI runs, tool call logs, and pending human-approval draft vouchers.';