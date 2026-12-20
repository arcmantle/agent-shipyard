-- Tenant-scoped project groups and single-group project memberships (ADR_7T4AX47KXN842VG8YV1HJS5844).
-- Stored outside the single-project entity relations table.
-- Forces row-level security on app.tenant_id.

CREATE TABLE project_groups (
    tenant_id text NOT NULL,
    id uuid NOT NULL,
    name text NOT NULL,
    description text,
    color text NOT NULL,
    icon text NOT NULL,
    sort_order integer DEFAULT 0 NOT NULL,
    created_at text NOT NULL,
    updated_at text NOT NULL,
    CONSTRAINT project_groups_pkey PRIMARY KEY (tenant_id, id),
    CONSTRAINT project_groups_name_check CHECK ((btrim(name) <> ''::text)),
    CONSTRAINT project_groups_color_check CHECK ((btrim(color) <> ''::text)),
    CONSTRAINT project_groups_icon_check CHECK ((btrim(icon) <> ''::text))
);

ALTER TABLE ONLY project_groups ENABLE ROW LEVEL SECURITY;
ALTER TABLE ONLY project_groups FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON project_groups
    USING ((tenant_id = current_setting('app.tenant_id'::text, true)))
    WITH CHECK ((tenant_id = current_setting('app.tenant_id'::text, true)));

CREATE UNIQUE INDEX project_groups_tenant_name_lower_key
    ON project_groups USING btree (tenant_id, lower(name));

CREATE INDEX project_groups_tenant_sort_idx
    ON project_groups USING btree (tenant_id, sort_order, lower(name), id);

CREATE TABLE project_group_members (
    tenant_id text NOT NULL,
    group_id uuid NOT NULL,
    project_id uuid NOT NULL,
    created_at text NOT NULL,
    CONSTRAINT project_group_members_pkey PRIMARY KEY (tenant_id, group_id, project_id),
    CONSTRAINT project_group_members_tenant_project_key UNIQUE (tenant_id, project_id),
    CONSTRAINT project_group_members_tenant_id_group_id_fkey FOREIGN KEY (tenant_id, group_id) REFERENCES project_groups(tenant_id, id) ON DELETE CASCADE,
    CONSTRAINT project_group_members_tenant_id_project_id_fkey FOREIGN KEY (tenant_id, project_id) REFERENCES entities(tenant_id, id) ON DELETE CASCADE
);

ALTER TABLE ONLY project_group_members ENABLE ROW LEVEL SECURITY;
ALTER TABLE ONLY project_group_members FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON project_group_members
    USING ((tenant_id = current_setting('app.tenant_id'::text, true)))
    WITH CHECK ((tenant_id = current_setting('app.tenant_id'::text, true)));
