-- Generic external-tracker links for initiatives (e.g., Asana).
-- Enforces at most one link per provider per initiative within a tenant.
-- Forces row-level security on app.tenant_id.

CREATE TABLE external_tracker_links (
    tenant_id text NOT NULL,
    id uuid NOT NULL,
    project_id uuid NOT NULL,
    initiative_id uuid NOT NULL,
    provider text NOT NULL,
    parent_external_id text NOT NULL,
    managed_subtask_id text,
    last_push_at text,
    last_push_hash text,
    created_at text NOT NULL,
    updated_at text NOT NULL,
    CONSTRAINT external_tracker_links_pkey PRIMARY KEY (tenant_id, id),
    CONSTRAINT external_tracker_links_tenant_initiative_provider_key UNIQUE (tenant_id, initiative_id, provider),
    CONSTRAINT external_tracker_links_provider_check CHECK (((btrim(provider) <> ''::text) AND (provider = lower(btrim(provider))))),
    CONSTRAINT external_tracker_links_parent_external_id_check CHECK ((btrim(parent_external_id) <> ''::text)),
    CONSTRAINT external_tracker_links_tenant_id_project_id_fkey FOREIGN KEY (tenant_id, project_id) REFERENCES entities(tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT external_tracker_links_tenant_id_initiative_id_fkey FOREIGN KEY (tenant_id, initiative_id) REFERENCES entities(tenant_id, id) ON DELETE CASCADE
);

ALTER TABLE ONLY external_tracker_links ENABLE ROW LEVEL SECURITY;
ALTER TABLE ONLY external_tracker_links FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON external_tracker_links
    USING ((tenant_id = current_setting('app.tenant_id'::text, true)))
    WITH CHECK ((tenant_id = current_setting('app.tenant_id'::text, true)));

CREATE INDEX external_tracker_links_tenant_project_idx
    ON external_tracker_links USING btree (tenant_id, project_id, initiative_id, provider);
