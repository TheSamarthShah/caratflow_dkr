-- Passwords now live only in the control database (control.client_login.password_hash),
-- linked to this table by control.client_login.user_id = core.users.id.
-- The column stays for now so applied scripts keep working; a later script can drop it.
ALTER TABLE core.users ALTER COLUMN password_hash DROP NOT NULL;
COMMENT ON COLUMN core.users.password_hash IS 'Unused. Passwords live in caratflow_control.control.client_login.';
