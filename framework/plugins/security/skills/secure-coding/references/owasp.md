# OWASP (operational summary)
- Broken access control: server-side check per resource; test IDOR with another user.
- Injection: parameters, ORM, output escaping; no eval.
- SSRF: destination allowlist; block internal IPs/metadata.
- XSS: context-aware escaping; CSP; no innerHTML with user data.
- CSRF: SameSite + token on forms that use a session cookie.
- Logging: record security events without personal data.
