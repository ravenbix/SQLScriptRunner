# SQLScriptRunner

> **Temporary rule (remove before the initial release PR):** until the owner raises the initial release PR, work only on the `initial-release` branch. Do not push, open a PR or merge to `main`. This rule overrides the branch and PR steps below and in `docs/agents/issue-tracker.md`.

.NET 10 + Avalonia desktop app. Develop in the devcontainer (`.devcontainer/`): it gives the .NET SDK and a SQL Server 2025 instance at `localhost,1433`.

- Build: `dotnet build SQLScriptRunner.sln`
- Work on feature branches. Merge to `main` through a PR. CI builds each PR to `main`, and the `build` check must pass before merge.

## Agent skills

### Issue tracker

Issues live in GitHub Issues for ravenbix/SQLScriptRunner. A PR merge closes the ticket. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default triage labels, plus `in-progress` and `in-review` work-state labels. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: one `GLOSSARY.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.
