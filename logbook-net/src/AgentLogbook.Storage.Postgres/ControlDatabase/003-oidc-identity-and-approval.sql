-- Replace single Entra ObjectId with generic OIDC (issuer, subject) identity,
-- persist instance admin status, and add request-access approval status and note.

ALTER TABLE control_users RENAME COLUMN entra_object_id TO subject;
ALTER TABLE control_users DROP CONSTRAINT control_users_entra_object_id_key;

ALTER TABLE control_users ADD COLUMN issuer text NOT NULL DEFAULT 'local';
ALTER TABLE control_users ALTER COLUMN issuer DROP DEFAULT;
ALTER TABLE control_users ADD CONSTRAINT control_users_issuer_subject_key UNIQUE (issuer, subject);

ALTER TABLE control_users ADD COLUMN is_instance_admin boolean NOT NULL DEFAULT false;

ALTER TABLE control_users ADD COLUMN approval_status text NOT NULL DEFAULT 'approved';
ALTER TABLE control_users ALTER COLUMN approval_status SET DEFAULT 'pending';
ALTER TABLE control_users ADD CONSTRAINT control_users_approval_status_check CHECK (approval_status IN ('pending', 'approved', 'denied'));

ALTER TABLE control_users ADD COLUMN request_note text;
