-- Typo-tolerant search. The extension gives trigram similarity, and the GIN indexes let the database
-- find records that hold a word close to the query word, without the host reading every record.
-- pg_trgm is a trusted extension, so the owner of the database can create it.

CREATE EXTENSION IF NOT EXISTS pg_trgm;

CREATE INDEX context_terms_search_trgm_idx ON context_terms USING gin (((term || ' '::text) || definition) gin_trgm_ops);

CREATE INDEX contexts_search_trgm_idx ON contexts USING gin (((title || ' '::text) || summary) gin_trgm_ops);

CREATE INDEX entities_search_trgm_idx ON entities USING gin (((title || ' '::text) || body) gin_trgm_ops);

CREATE INDEX entities_title_trgm_idx ON entities USING gin (title gin_trgm_ops);

CREATE INDEX issue_comments_search_trgm_idx ON issue_comments USING gin (body gin_trgm_ops);

CREATE INDEX plan_entries_search_trgm_idx ON plan_entries USING gin (body gin_trgm_ops);
