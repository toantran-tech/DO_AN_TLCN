# Repository Guidelines

## Project Structure & Module Organization
Paths in this guide are relative to `washgo-be/`.

WashGo is a .NET 8 backend built with ABP and Entity Framework Core. `WashGo.HttpApi.Host/` hosts the API; `WashGo.Background.Host/` hosts background processing. Under `src/`, `WashGo.HttpApi` contains endpoints and SignalR hubs, `WashGo.Application` implements use cases, `WashGo.Application.Contracts` defines DTOs and service interfaces, and `WashGo.Domain` holds business entities and rules. Shared types live in `WashGo.Domain.Shared` and `src/Core/`. Persistence, repositories, seeding, and migrations belong in `WashGo.EntityFrameworkCore`. Keep changes in the appropriate layer.

Regression projects and scripts live in `tests/smoke/`; isolated API testing lives in `tests/ci/`. See `docs/` for API contracts and operational guidance. Email templates and assets are under `src/WashGo.Application/Features/AuthApplication/Templates/`.

## Build, Test, and Development Commands
Run from `washgo-be/` with the .NET 8 SDK specified by `global.json`:

- `dotnet restore WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj` — restore dependencies.
- `dotnet build WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj -c Release --no-restore` — build the API.
- `dotnet run --project WashGo.HttpApi.Host/WashGo.HttpApi.Host.csproj` — start locally after configuring services.
- `./tools/ci/Analyze.ps1` — check changed-line whitespace and PowerShell syntax.
- `./tests/ci/Run-ApiSmoke.ps1` — run regressions and an isolated Docker API/PostgreSQL stack; requires Docker Desktop.
- `./tools/ci/Security.ps1` — scan secrets and audit NuGet dependencies; requires Gitleaks and advisory access.

## Coding Style & Naming Conventions
Follow nearby C# code: four-space indentation, PascalCase types and public members, camelCase parameters and locals, and `I`-prefixed interfaces. Preserve each file's namespace and brace style. Use descriptive suffixes such as `AppService`, `Dto`, `Command`, and `Query`. Respect nullable annotations. Use the existing analysis script; no repository-wide formatter configuration is present.

## Testing Guidelines
Tests use executable .NET regression projects and PowerShell smoke scripts. For example: `dotnet run --project tests/smoke/Mapping/Mapping.csproj -c Release`. Add checks to the relevant feature suite; use descriptive kebab-case names for smoke scripts. Run affected suites and applicable CI checks. No numeric coverage threshold is documented. Consult `docs/BACKEND_CI_GUIDE.md` before running scripts requiring fixtures.

## Commit & Pull Request Guidelines
History mixes imperative summaries with scoped prefixes such as `feat(payment):` and `test(locker):`; prefer the scoped form. Keep commits focused. Target `develop` for normal PRs, describe behavior changes, link relevant issues, and report validation results. Update API documentation when contracts change and ensure CI passes.

## Security & Configuration
Use host `appsettings.example.json` files as configuration references. Keep credentials, `.env` files, and generated test reports out of commits. Use isolated test databases and preserve security gates for High/Critical dependency findings.

## Agent Workflow & Context Efficiency
- Start with the relevant feature, module, and entry points. Avoid scanning the entire repository unless necessary.
- Read only the files and documentation relevant to the current task.
- Use targeted searches (rg, file names, and symbol names) before opening large files.
- Avoid repeatedly reading unchanged files when the existing context is sufficient.
- Exclude generated files, build outputs, binaries, and large logs from routine exploration.
- Reuse existing services, DTOs, repositories, utilities, and architectural patterns.
- Keep changes focused on the requested task. Avoid unrelated refactoring.
- Do not introduce new dependencies or modify public API contracts unnecessarily.
- Preserve existing business logic, authorization rules, and data integrity.
- For complex tasks, establish a concise implementation plan before editing.
- Run targeted tests first, then broader validation when required by the affected scope.
- Keep tool output concise while preserving relevant errors and warnings.
- Report changed files, validation results, and remaining risks concisely.
- Never claim that a build or test passed unless it was actually executed successfully.
