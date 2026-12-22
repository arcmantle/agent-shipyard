CREATE TABLE IF NOT EXISTS schema_migrations (
	version INTEGER PRIMARY KEY,
	applied_at TIMESTAMPTZ NOT NULL
);

CREATE TABLE IF NOT EXISTS workspaces (
	workspace TEXT PRIMARY KEY,
	created_at TIMESTAMPTZ NOT NULL
);

CREATE TABLE IF NOT EXISTS graph_versions (
	workspace TEXT NOT NULL,
	version BIGINT NOT NULL,
	published_at TIMESTAMPTZ NOT NULL,
	PRIMARY KEY (workspace, version)
);

CREATE TABLE IF NOT EXISTS lexical_state (
	workspace TEXT PRIMARY KEY,
	indexed_version BIGINT NOT NULL
);

CREATE TABLE IF NOT EXISTS file_contributions (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	project_id TEXT COLLATE "C" NOT NULL,
	extractor_name TEXT COLLATE "C" NOT NULL,
	extractor_version TEXT NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version)
);

CREATE TABLE IF NOT EXISTS contribution_extensions (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	extension TEXT COLLATE "C" NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, extension)
);

CREATE TABLE IF NOT EXISTS contribution_nodes (
	row_id BIGINT GENERATED ALWAYS AS IDENTITY UNIQUE,
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	node_id TEXT COLLATE "C" NOT NULL,
	kind TEXT COLLATE "C" NOT NULL,
	label TEXT NOT NULL,
	qualified_name TEXT COLLATE "C" NOT NULL,
	span_path TEXT COLLATE "C" NOT NULL,
	start_line INTEGER NOT NULL,
	start_column INTEGER NOT NULL,
	end_line INTEGER NOT NULL,
	end_column INTEGER NOT NULL,
	file_hash TEXT NOT NULL,
	extractor TEXT NOT NULL,
	provenance TEXT NOT NULL,
	confidence TEXT NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, node_id)
);
CREATE INDEX IF NOT EXISTS contribution_nodes_visible
	ON contribution_nodes (workspace, valid_from_version, row_id);
CREATE INDEX IF NOT EXISTS contribution_nodes_node_visible
	ON contribution_nodes (workspace, node_id) INCLUDE (valid_from_version, valid_to_version);

CREATE TABLE IF NOT EXISTS contribution_edges (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	source_id TEXT COLLATE "C" NOT NULL,
	target_id TEXT COLLATE "C" NOT NULL,
	relation TEXT COLLATE "C" NOT NULL,
	span_path TEXT COLLATE "C" NOT NULL,
	start_line INTEGER NOT NULL,
	start_column INTEGER NOT NULL,
	end_line INTEGER NOT NULL,
	end_column INTEGER NOT NULL,
	file_hash TEXT NOT NULL,
	extractor TEXT NOT NULL,
	provenance TEXT NOT NULL,
	confidence TEXT NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target_id, relation)
);
CREATE INDEX IF NOT EXISTS contribution_edges_source_visible
	ON contribution_edges (workspace, source_id) INCLUDE (valid_from_version, valid_to_version);
CREATE INDEX IF NOT EXISTS contribution_edges_target_visible
	ON contribution_edges (workspace, target_id) INCLUDE (valid_from_version, valid_to_version);

CREATE TABLE IF NOT EXISTS contribution_catalog_units (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	node_id TEXT COLLATE "C" NOT NULL,
	name TEXT NOT NULL,
	kind TEXT COLLATE "C" NOT NULL,
	owner TEXT NOT NULL,
	signature TEXT NOT NULL,
	comments TEXT NOT NULL,
	identifier_tokens TEXT NOT NULL,
	declaration_source TEXT NOT NULL DEFAULT '',
	PRIMARY KEY (workspace, source_path, valid_from_version, node_id)
);
CREATE INDEX IF NOT EXISTS contribution_catalog_units_node
	ON contribution_catalog_units (workspace, node_id) INCLUDE (valid_from_version, valid_to_version);

CREATE TABLE IF NOT EXISTS contribution_catalog_unit_coverage (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	PRIMARY KEY (workspace, source_path, valid_from_version)
);

CREATE TABLE IF NOT EXISTS contribution_dependencies (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	target_path TEXT COLLATE "C" NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, target_path)
);
CREATE INDEX IF NOT EXISTS contribution_dependencies_visible
	ON contribution_dependencies (workspace, target_path) INCLUDE (valid_from_version, valid_to_version);

CREATE TABLE IF NOT EXISTS contribution_exported_surfaces (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	node_id TEXT COLLATE "C" NOT NULL,
	name TEXT COLLATE "C" NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, node_id, name)
);

CREATE TABLE IF NOT EXISTS contribution_diagnostics (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	severity TEXT COLLATE "C" NOT NULL,
	message TEXT COLLATE "C" NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, severity, message)
);

CREATE TABLE IF NOT EXISTS contribution_unresolved_references (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	source_id TEXT COLLATE "C" NOT NULL,
	target TEXT COLLATE "C" NOT NULL,
	kind TEXT COLLATE "C" NOT NULL,
	ambiguous BOOLEAN NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target, kind)
);

CREATE TABLE IF NOT EXISTS contribution_module_bindings (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	source_id TEXT COLLATE "C" NOT NULL,
	target TEXT COLLATE "C" NOT NULL,
	kind TEXT COLLATE "C" NOT NULL,
	imported_name TEXT COLLATE "C" NOT NULL,
	exported_name TEXT COLLATE "C" NOT NULL,
	local_name TEXT COLLATE "C" NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target, kind, imported_name, exported_name, local_name)
);

CREATE TABLE IF NOT EXISTS contribution_symbol_references (
	workspace TEXT COLLATE "C" NOT NULL,
	source_path TEXT COLLATE "C" NOT NULL,
	valid_from_version BIGINT NOT NULL,
	valid_to_version BIGINT,
	source_id TEXT COLLATE "C" NOT NULL,
	target TEXT COLLATE "C" NOT NULL,
	receiver_type TEXT NOT NULL DEFAULT '',
	relation TEXT COLLATE "C" NOT NULL,
	span_path TEXT COLLATE "C" NOT NULL,
	start_line INTEGER NOT NULL,
	start_column INTEGER NOT NULL,
	end_line INTEGER NOT NULL,
	end_column INTEGER NOT NULL,
	file_hash TEXT NOT NULL,
	extractor TEXT NOT NULL,
	provenance TEXT NOT NULL,
	confidence TEXT NOT NULL,
	PRIMARY KEY (workspace, source_path, valid_from_version, source_id, target, relation)
);

CREATE TABLE IF NOT EXISTS workspace_nodes (
	row_id BIGINT GENERATED ALWAYS AS IDENTITY UNIQUE,
	workspace TEXT COLLATE "C" NOT NULL,
	version BIGINT NOT NULL,
	node_id TEXT COLLATE "C" NOT NULL,
	kind TEXT COLLATE "C" NOT NULL,
	label TEXT NOT NULL,
	qualified_name TEXT COLLATE "C" NOT NULL,
	span_path TEXT COLLATE "C" NOT NULL,
	start_line INTEGER NOT NULL,
	start_column INTEGER NOT NULL,
	end_line INTEGER NOT NULL,
	end_column INTEGER NOT NULL,
	file_hash TEXT NOT NULL,
	extractor TEXT NOT NULL,
	provenance TEXT NOT NULL,
	confidence TEXT NOT NULL,
	PRIMARY KEY (workspace, version, node_id)
);

CREATE TABLE IF NOT EXISTS workspace_edges (
	workspace TEXT COLLATE "C" NOT NULL,
	version BIGINT NOT NULL,
	source_id TEXT COLLATE "C" NOT NULL,
	target_id TEXT COLLATE "C" NOT NULL,
	relation TEXT COLLATE "C" NOT NULL,
	span_path TEXT COLLATE "C" NOT NULL,
	start_line INTEGER NOT NULL,
	start_column INTEGER NOT NULL,
	end_line INTEGER NOT NULL,
	end_column INTEGER NOT NULL,
	file_hash TEXT NOT NULL,
	extractor TEXT NOT NULL,
	provenance TEXT NOT NULL,
	confidence TEXT NOT NULL,
	resolved_fact_owner TEXT COLLATE "C" NOT NULL,
	PRIMARY KEY (workspace, version, source_id, target_id, relation)
);
CREATE INDEX IF NOT EXISTS workspace_edges_source
	ON workspace_edges (workspace, version, source_id);
CREATE INDEX IF NOT EXISTS workspace_edges_target
	ON workspace_edges (workspace, version, target_id);

-- Convention: row_key = +row_id for contribution_nodes, row_key = -row_id for workspace_nodes.
CREATE TABLE IF NOT EXISTS node_search (
	workspace TEXT NOT NULL,
	row_key BIGINT NOT NULL,
	label TEXT NOT NULL,
	qualified_name TEXT NOT NULL,
	span_path TEXT NOT NULL,
	kind TEXT NOT NULL,
	identifier_tokens TEXT NOT NULL,
	search_vector TSVECTOR NOT NULL,
	PRIMARY KEY (workspace, row_key)
);
CREATE INDEX IF NOT EXISTS node_search_vector_gin
	ON node_search USING GIN (search_vector);

CREATE TABLE IF NOT EXISTS catalog_entries (
	workspace TEXT NOT NULL,
	version BIGINT NOT NULL,
	valid_to_version BIGINT,
	unit_input TEXT NOT NULL DEFAULT '',
	node_id TEXT NOT NULL,
	name TEXT NOT NULL,
	input_fingerprint TEXT NOT NULL,
	deterministic_synopsis TEXT NOT NULL,
	copilot_synopsis TEXT NOT NULL,
	ollama_synopsis TEXT NOT NULL,
	claude_synopsis TEXT NOT NULL,
	PRIMARY KEY (workspace, version, node_id)
);
CREATE INDEX IF NOT EXISTS catalog_entries_visible
	ON catalog_entries (workspace, node_id, version, valid_to_version);

CREATE TABLE IF NOT EXISTS catalog_search (
	workspace TEXT NOT NULL,
	version BIGINT NOT NULL,
	node_id TEXT NOT NULL,
	name TEXT NOT NULL,
	deterministic_synopsis TEXT NOT NULL,
	copilot_synopsis TEXT NOT NULL,
	ollama_synopsis TEXT NOT NULL,
	claude_synopsis TEXT NOT NULL,
	search_vector TSVECTOR NOT NULL,
	PRIMARY KEY (workspace, version, node_id)
);
CREATE INDEX IF NOT EXISTS catalog_search_vector_gin
	ON catalog_search USING GIN (search_vector);

CREATE TABLE IF NOT EXISTS catalog_embeddings (
	embedding_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	workspace TEXT NOT NULL,
	version BIGINT NOT NULL,
	valid_to_version BIGINT,
	node_id TEXT NOT NULL,
	source TEXT NOT NULL,
	text TEXT NOT NULL,
	dimensions INTEGER NOT NULL,
	vector BYTEA NOT NULL,
	UNIQUE (workspace, version, node_id, source)
);
CREATE INDEX IF NOT EXISTS catalog_embeddings_visible
	ON catalog_embeddings (workspace, node_id, source, version, valid_to_version);

CREATE TABLE IF NOT EXISTS catalog_tasks (
	workspace TEXT PRIMARY KEY,
	graph_version BIGINT NOT NULL,
	state TEXT NOT NULL,
	process_id INTEGER NOT NULL DEFAULT 0,
	started_at TIMESTAMPTZ NOT NULL,
	finished_at TIMESTAMPTZ,
	completed_units INTEGER NOT NULL,
	total_units INTEGER NOT NULL,
	stage TEXT NOT NULL DEFAULT '',
	changed_paths TEXT NOT NULL,
	failure TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS copilot_planner_metrics (
	metric_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	recorded_at TIMESTAMPTZ NOT NULL,
	day TEXT NOT NULL,
	model TEXT NOT NULL,
	max_ai_credits INTEGER NOT NULL,
	outcome TEXT NOT NULL,
	duration_ns BIGINT NOT NULL,
	prompt_bytes BIGINT NOT NULL,
	response_bytes BIGINT NOT NULL,
	output_tokens BIGINT,
	output_tokens_availability TEXT NOT NULL,
	output_tokens_estimate_method TEXT NOT NULL,
	session_total_nano_aiu BIGINT,
	session_total_nano_aiu_availability TEXT NOT NULL,
	session_total_nano_aiu_estimate_method TEXT NOT NULL,
	actual_model TEXT NOT NULL DEFAULT '',
	input_tokens BIGINT,
	cache_read_tokens BIGINT,
	cache_write_tokens BIGINT,
	reasoning_tokens BIGINT,
	premium_request_credits BIGINT,
	user_requests BIGINT,
	api_duration_ms BIGINT
);
CREATE INDEX IF NOT EXISTS copilot_planner_metrics_daily
	ON copilot_planner_metrics (day, model, max_ai_credits);

CREATE TABLE IF NOT EXISTS claude_planner_metrics (
	metric_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	recorded_at TIMESTAMPTZ NOT NULL,
	day TEXT NOT NULL,
	model TEXT NOT NULL,
	actual_model TEXT NOT NULL,
	fallback_model TEXT NOT NULL,
	max_budget_usd DOUBLE PRECISION NOT NULL,
	effort TEXT NOT NULL,
	outcome TEXT NOT NULL,
	duration_ns BIGINT NOT NULL,
	prompt_bytes BIGINT NOT NULL,
	response_bytes BIGINT NOT NULL,
	input_tokens BIGINT,
	input_tokens_availability TEXT NOT NULL,
	output_tokens BIGINT,
	output_tokens_availability TEXT NOT NULL,
	api_duration_ms BIGINT,
	api_duration_ms_availability TEXT NOT NULL,
	cost_usd DOUBLE PRECISION,
	cost_usd_availability TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS claude_planner_metrics_daily
	ON claude_planner_metrics (day, model, effort);

CREATE TABLE IF NOT EXISTS spending_reservations (
	reservation_id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
	recorded_at TIMESTAMPTZ NOT NULL,
	provider TEXT NOT NULL,
	unit TEXT NOT NULL,
	amount DOUBLE PRECISION NOT NULL
);
CREATE INDEX IF NOT EXISTS spending_reservations_usage
	ON spending_reservations (provider, unit, recorded_at);
