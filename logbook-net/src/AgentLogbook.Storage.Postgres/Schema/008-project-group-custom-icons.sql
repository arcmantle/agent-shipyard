-- Optional uploaded custom raster icon for tenant-scoped project groups (max 1 MB).
-- All three columns are either all NULL or all valid non-NULL values together.

ALTER TABLE project_groups
    ADD COLUMN custom_icon_content_type text,
    ADD COLUMN custom_icon_bytes bytea,
    ADD COLUMN custom_icon_hash text,
    ADD CONSTRAINT project_groups_custom_icon_tuple_check CHECK (
        (custom_icon_content_type IS NULL AND custom_icon_bytes IS NULL AND custom_icon_hash IS NULL)
        OR (
            custom_icon_content_type IS NOT NULL
            AND btrim(custom_icon_content_type) <> ''::text
            AND custom_icon_bytes IS NOT NULL
            AND octet_length(custom_icon_bytes) > 0
            AND octet_length(custom_icon_bytes) <= 1048576
            AND custom_icon_hash IS NOT NULL
            AND custom_icon_hash ~ '^[a-f0-9]{64}$'
        )
    );
