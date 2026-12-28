-- Agent Logbook control database schema, baseline `agent-logbook-control-baseline-1`.
-- The control database holds hosted users, tenants, memberships, pre-assignments and data-database routing.
-- Role grants are applied by the control schema initializer, not here, because role names are deployment configuration.

CREATE TABLE control_users (
    id uuid PRIMARY KEY,
    entra_object_id text NOT NULL,
    display_name text,
    email text,
    upn text,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT control_users_entra_object_id_key UNIQUE (entra_object_id)
);

CREATE INDEX control_users_email_idx ON control_users (email);
CREATE INDEX control_users_upn_idx ON control_users (upn);

-- A tenant without database_name lives in the shared data database. owner_user_id is set for a personal tenant only,
-- so the unique constraint on it gives each user at most one personal tenant.
CREATE TABLE control_tenants (
    id uuid PRIMARY KEY,
    slug text NOT NULL,
    display_name text NOT NULL,
    kind text NOT NULL,
    status text NOT NULL DEFAULT 'active',
    database_name text,
    owner_user_id uuid REFERENCES control_users (id),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT control_tenants_slug_key UNIQUE (slug),
    CONSTRAINT control_tenants_database_name_key UNIQUE (database_name),
    CONSTRAINT control_tenants_owner_user_id_key UNIQUE (owner_user_id),
    CONSTRAINT control_tenants_slug_check CHECK (slug ~ '^[a-z0-9][a-z0-9-]{0,41}$'),
    CONSTRAINT control_tenants_kind_check CHECK (kind IN ('personal', 'shared')),
    CONSTRAINT control_tenants_status_check CHECK (status IN ('active', 'archived')),
    CONSTRAINT control_tenants_personal_check CHECK ((kind = 'personal') = (owner_user_id IS NOT NULL) AND (kind <> 'personal' OR database_name IS NULL))
);

CREATE TABLE control_tenant_memberships (
    tenant_id uuid NOT NULL REFERENCES control_tenants (id) ON DELETE CASCADE,
    user_id uuid NOT NULL REFERENCES control_users (id) ON DELETE CASCADE,
    role text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, user_id),
    CONSTRAINT control_tenant_memberships_role_check CHECK (role IN ('reader', 'writer', 'admin'))
);

CREATE INDEX control_tenant_memberships_user_id_idx ON control_tenant_memberships (user_id);

-- A grant for a user who has not signed in yet. A sign-in that matches it turns it into a membership.
CREATE TABLE control_tenant_preassignments (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL REFERENCES control_tenants (id) ON DELETE CASCADE,
    match_kind text NOT NULL,
    match_value text NOT NULL,
    role text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT control_tenant_preassignments_match_key UNIQUE (tenant_id, match_kind, match_value),
    CONSTRAINT control_tenant_preassignments_kind_check CHECK (match_kind IN ('email', 'oid')),
    CONSTRAINT control_tenant_preassignments_role_check CHECK (role IN ('reader', 'writer', 'admin'))
);

CREATE INDEX control_tenant_preassignments_value_idx ON control_tenant_preassignments (match_kind, match_value);
