---
paths:
  - "**/*.cs"
  - "**/*.csproj"
  - "**/Directory.*.props"
  - "**/*.slnx"
  - "**/*.sln"
---

# .NET
- Repository convention first; skill `backend:dotnet` for detail.
- async up to the edge, no .Result/.Wait(); CancellationToken passed down.
- Nullable and warnings as errors; do not suppress without a written reason.
- Domain/Core does not reference Infrastructure/UI.
- Validate with `dotnet build` and the affected test.
