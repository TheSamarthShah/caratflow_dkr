-- ============================================================================
-- A save of a NEW tag is safe to repeat, as for bills (114) and estimates (118).
--
-- The tag screen makes one random key per new piece and sends it with every save of that piece until it has an id;
-- "add another" starts the next piece with a new key. The server looks the key up first: a repeat of a save that did
-- arrive answers the tag it stored and writes nothing (no second piece, no second ENTRY movement). Two equal saves at
-- the same moment: the unique index stops the second (TagService matches it by name).
--
-- Backward compatible (AGENTS.md): the column is nullable and the previous API version never writes it. A tag keeps
-- its key for good (the API never updates it). The change history (109) records every column, so it covers this one
-- without being attached again.
-- ============================================================================

ALTER TABLE inventory.tag ADD COLUMN save_key UUID;

CREATE UNIQUE INDEX ux_tag_save_key ON inventory.tag (save_key) WHERE save_key IS NOT NULL;
