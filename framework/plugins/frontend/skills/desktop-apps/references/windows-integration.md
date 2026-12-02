# Windows integration
- Startup: HKCU\...\Run (no admin) or a per-user Task Scheduler entry.
- Single instance: named Local\ Mutex.
- Secrets: DPAPI CurrentUser.
- Notifications: toast; group routine events.
- Packaging: dotnet publish self-contained/single-file; MSIX when identity is needed.
