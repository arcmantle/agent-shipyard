-- Shorten existing personal tenant slugs from personal-<32-hex-uuid> to personal-<6-char lowercase Crockford Base32>
-- using the same 32-bit FNV-1a hash of id::text as TenantSlug.PersonalSlug.

DO $$
DECLARE
    alphabet CONSTANT text := '0123456789abcdefghjkmnpqrstvwxyz';
    rec RECORD;
    id_text text;
    hash bigint;
    code text;
    base_slug text;
    candidate text;
    suffix integer;
    i integer;
BEGIN
    FOR rec IN
        SELECT id
        FROM control_tenants
        WHERE kind = 'personal' AND slug ~ '^personal-[0-9a-f]{32}$'
        ORDER BY created_at, id
    LOOP
        id_text := rec.id::text;
        hash := 2166136261;
        FOR i IN 1..length(id_text) LOOP
            hash := ((hash # ascii(substr(id_text, i, 1))::bigint) * 16777619) & 4294967295;
        END LOOP;

        code := '';
        FOR i IN 0..5 LOOP
            code := substr(alphabet, ((hash & 31)::int) + 1, 1) || code;
            hash := hash >> 5;
        END LOOP;

        base_slug := 'personal-' || code;
        candidate := base_slug;
        suffix := 2;
        WHILE EXISTS (SELECT 1 FROM control_tenants WHERE slug = candidate AND id <> rec.id) LOOP
            candidate := base_slug || '-' || suffix::text;
            suffix := suffix + 1;
        END LOOP;

        UPDATE control_tenants
        SET slug = candidate, updated_at = now()
        WHERE id = rec.id;
    END LOOP;
END
$$;
