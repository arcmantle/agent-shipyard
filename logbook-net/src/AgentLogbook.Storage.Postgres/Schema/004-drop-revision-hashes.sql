-- A history step is only a reverse patch. The source hash and the target hash of a step are not used any more.
-- Dropping the columns also drops their length constraints. The old rows stay: their patches are unchanged.
-- patch_format stays, because the reverse patch bytes still carry a format number and Apply refuses an unknown one.

ALTER TABLE revision_entries
    DROP CONSTRAINT revision_entries_source_hash_length,
    DROP CONSTRAINT revision_entries_target_hash_length,
    DROP COLUMN source_hash,
    DROP COLUMN target_hash;
