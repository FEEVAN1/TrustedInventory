-- Cluster bootstrap addendum for in-house identity (DEC-114). Run once per cluster by a superuser after 0003_metrics.sql.
-- ti_identity is the only login that reaches the identity schema: accounts, password hashes, authenticator keys, OIDC clients and
-- tokens. It has no access to tenant data (schema ti) or the control plane (schema cp), and no tenant runtime role can read idp
-- (IDN-008). Its password is set separately by the deployment, never here.
CREATE ROLE ti_identity LOGIN NOBYPASSRLS NOINHERIT;

CREATE SCHEMA idp AUTHORIZATION ti_owner;
REVOKE ALL ON SCHEMA idp FROM PUBLIC;
GRANT USAGE ON SCHEMA idp TO ti_identity;
