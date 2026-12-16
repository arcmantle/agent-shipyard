-- Live orchestration tracking tables for the orchestrate skill.
-- Kept separate from entities, derived initiative status, and portable project export/import.
-- Both tables force row-level security on app.tenant_id.

CREATE TABLE orchestration_runs (
    tenant_id text NOT NULL,
    id uuid NOT NULL,
    reference text NOT NULL,
    project_id uuid NOT NULL,
    initiative_id uuid NOT NULL,
    status text NOT NULL,
    phase text NOT NULL,
    current_wave integer,
    summary text DEFAULT ''::text NOT NULL,
    stop_reason text,
    host_label text,
    workspace_label text,
    started_by text NOT NULL,
    started_at text NOT NULL,
    last_activity_at text NOT NULL,
    ended_at text,
    ended_by text,
    stopped_by text,
    CONSTRAINT orchestration_runs_pkey PRIMARY KEY (tenant_id, id),
    CONSTRAINT orchestration_runs_tenant_id_reference_key UNIQUE (tenant_id, reference),
    CONSTRAINT orchestration_runs_status_check CHECK ((status = ANY (ARRAY['running'::text, 'blocked'::text, 'completed'::text, 'stopped'::text, 'cancelled'::text]))),
    CONSTRAINT orchestration_runs_phase_check CHECK ((phase = ANY (ARRAY['planning'::text, 'executing'::text, 'gap-check'::text, 'completeness-check'::text]))),
    CONSTRAINT orchestration_runs_ended_by_check CHECK (((ended_by IS NULL) OR (ended_by = ANY (ARRAY['orchestrator'::text, 'stop-hook'::text, 'user'::text, 'superseded'::text])))),
    CONSTRAINT orchestration_runs_current_wave_check CHECK (((current_wave IS NULL) OR (current_wave > 0))),
    CONSTRAINT orchestration_runs_tenant_id_project_id_fkey FOREIGN KEY (tenant_id, project_id) REFERENCES entities(tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT orchestration_runs_tenant_id_initiative_id_fkey FOREIGN KEY (tenant_id, initiative_id) REFERENCES entities(tenant_id, id) ON DELETE CASCADE
);

ALTER TABLE ONLY orchestration_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE ONLY orchestration_runs FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON orchestration_runs
    USING ((tenant_id = current_setting('app.tenant_id'::text, true)))
    WITH CHECK ((tenant_id = current_setting('app.tenant_id'::text, true)));

CREATE UNIQUE INDEX orchestration_runs_active_initiative_idx
    ON orchestration_runs USING btree (tenant_id, initiative_id)
    WHERE (status = 'running'::text);

CREATE INDEX orchestration_runs_tenant_project_idx
    ON orchestration_runs USING btree (tenant_id, project_id, started_at DESC, id);

CREATE INDEX orchestration_runs_tenant_initiative_idx
    ON orchestration_runs USING btree (tenant_id, initiative_id, started_at DESC, id);

CREATE TABLE orchestration_sub_runs (
    tenant_id text NOT NULL,
    id uuid NOT NULL,
    reference text NOT NULL,
    run_id uuid NOT NULL,
    role text NOT NULL,
    issue_id uuid,
    wave integer,
    status text NOT NULL,
    summary text DEFAULT ''::text NOT NULL,
    started_at text NOT NULL,
    ended_at text,
    CONSTRAINT orchestration_sub_runs_pkey PRIMARY KEY (tenant_id, id),
    CONSTRAINT orchestration_sub_runs_tenant_id_reference_key UNIQUE (tenant_id, reference),
    CONSTRAINT orchestration_sub_runs_role_check CHECK ((role = ANY (ARRAY['builder'::text, 'gap-checker'::text, 'completeness-checker'::text]))),
    CONSTRAINT orchestration_sub_runs_status_check CHECK ((status = ANY (ARRAY['running'::text, 'completed'::text, 'blocked'::text, 'failed'::text, 'cancelled'::text]))),
    CONSTRAINT orchestration_sub_runs_wave_check CHECK (((wave IS NULL) OR (wave > 0))),
    CONSTRAINT orchestration_sub_runs_tenant_id_run_id_fkey FOREIGN KEY (tenant_id, run_id) REFERENCES orchestration_runs(tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT orchestration_sub_runs_tenant_id_issue_id_fkey FOREIGN KEY (tenant_id, issue_id) REFERENCES entities(tenant_id, id) ON DELETE SET NULL (issue_id)
);

ALTER TABLE ONLY orchestration_sub_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE ONLY orchestration_sub_runs FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON orchestration_sub_runs
    USING ((tenant_id = current_setting('app.tenant_id'::text, true)))
    WITH CHECK ((tenant_id = current_setting('app.tenant_id'::text, true)));

CREATE INDEX orchestration_sub_runs_tenant_run_idx
    ON orchestration_sub_runs USING btree (tenant_id, run_id, started_at, id);
