# Authentication, authorization and multi-tenancy
- OIDC/OAuth2 with PKCE for public clients; validate the JWT iss, aud, exp and signature.
- Short tokens + rotating refresh; revoke on logout.
- RBAC by permission, not by role names scattered through the code.
- Tenant resolved on the server (never from the request body); global filter + cross-tenant leak test.
