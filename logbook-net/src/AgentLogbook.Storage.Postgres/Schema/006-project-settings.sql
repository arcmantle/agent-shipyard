-- Generic per-project non-secret settings stored as one JSONB document per (tenant_id, project_id)
-- with revision and updated_at metadata (ADR_6K8S3NV2RM8F6T1YHFZK4MWB85).

ALTER TABLE project_settings
    ADD COLUMN settings jsonb DEFAULT '{}'::jsonb NOT NULL,
    ADD COLUMN revision integer DEFAULT 0 NOT NULL,
    ADD COLUMN updated_at text,
    ADD CONSTRAINT project_settings_settings_object_check CHECK ((jsonb_typeof(settings) = 'object'::text)),
    ADD CONSTRAINT project_settings_revision_check CHECK ((revision >= 0));
