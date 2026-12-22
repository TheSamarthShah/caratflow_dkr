-- ============================================================================
-- A save of a NEW bill is safe to repeat (D18 "The billing counter", "No answer").
--
-- The counter makes one random key per new bill and sends it with every save of that bill until it has an id. The
-- server looks the key up first: a repeat of a save that did arrive answers the bill it stored, and writes nothing.
-- Two equal saves at the same moment: the unique index stops the second (InvoiceService matches it by name).
--
-- Called save_key, not client_key: "client" means the shop's database here (D1).
--
-- Backward compatible (AGENTS.md): the column is nullable and the previous API version never writes it. A bill keeps
-- its key for good (the API never updates it). The D6 guard and the change history (109) compare and record every
-- column, so they cover this one without being attached again.
-- ============================================================================

ALTER TABLE sales.invoice ADD COLUMN save_key UUID;

CREATE UNIQUE INDEX ux_invoice_save_key ON sales.invoice (save_key) WHERE save_key IS NOT NULL;
