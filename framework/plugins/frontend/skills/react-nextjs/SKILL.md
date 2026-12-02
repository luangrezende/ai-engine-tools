---
name: react-nextjs
description: "React and Next.js: App Router, server and client components, cache, data fetching, state, forms, errors, performance and Core Web Vitals. Use when writing or reviewing React/Next."
---

# react-nextjs

Essentials:
- Server component by default; "use client" only where there is interactivity.
- Fetch data on the server, in parallel; avoid waterfalls.
- Local state first; global only for truly shared data; the server is the source of truth (React Query/SWR or server actions).
- Every flow has loading, empty, error and no-permission states (error.tsx, loading.tsx, Suspense).
- Never expose a secret in a client component or a NEXT_PUBLIC_ variable.

References (open only what you need):
- [rendering cache](references/rendering-cache.md)
- [state forms errors](references/state-forms-errors.md)
- [performance cwv](references/performance-cwv.md)

Validation: typecheck, lint, tests and Next build; screen checked at desktop and 360 px.
