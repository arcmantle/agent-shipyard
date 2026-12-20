-- Optional parent group reference for hierarchical tenant-scoped project groups (ADR_7CXHNTV1F29JQ8P7RNCC0PVZM8).
-- Enforces same-tenant ancestry via composite foreign key and prevents self-parenting.

ALTER TABLE project_groups
    ADD COLUMN parent_group_id uuid,
    ADD CONSTRAINT project_groups_parent_not_self_check CHECK (parent_group_id IS NULL OR parent_group_id <> id),
    ADD CONSTRAINT project_groups_tenant_id_parent_group_id_fkey
        FOREIGN KEY (tenant_id, parent_group_id)
        REFERENCES project_groups(tenant_id, id)
        ON DELETE SET NULL (parent_group_id);

CREATE INDEX project_groups_tenant_parent_idx
    ON project_groups USING btree (tenant_id, parent_group_id);
