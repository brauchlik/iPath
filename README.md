# iPath

iPath is a telepathology platform: groups and communities discuss medical cases (images, whole-slide images, comments, questionnaires).
It is one .NET process (an ASP.NET Core API that also serves the Vue web UI) plus a Capacitor mobile app and a desktop slide converter.

- Ground rules (architecture, code, data, tests, process): [docs/ground-rules.md](docs/ground-rules.md)
- Repository layout, release tags, CI rule: [docs/repo-layout.md](docs/repo-layout.md)
- Test runs: [docs/testing.md](docs/testing.md)
- The API the web UI and the apps use: [docs/api-for-ui.md](docs/api-for-ui.md)
- Architecture decisions: [docs/adr/](docs/adr/); design notes and mockups: [docs/design/](docs/design/)
- Deployment: [deploy/RUNBOOK.md](deploy/RUNBOOK.md), [deploy/PORTAINER.md](deploy/PORTAINER.md), [deploy/CHECKLIST.md](deploy/CHECKLIST.md)
- Before a merge or a release, nothing private may be in the tree: [docs/check-private-strings.md](docs/check-private-strings.md)
- Code comments and docs sometimes say "the K1a report (project archive)": such references point to internal planning notes that are not published. The rules themselves are in the code and its tests; the sprint ids are only labels.
- Licence: [LICENSE](LICENSE); third-party software: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

## Build and test

```bash
dotnet build iPath.slnx
dotnet test --project test/iPath.Api.Tests --filter-not-class "*.Postgres*"   # check run (Sqlite), see docs/testing.md
cd ui && npm ci && npm run lint && npx vitest run && npm run build            # web UI; apps/mobile has the same scripts
```

The SDK version is pinned in `global.json`. Settings come from environment variables or untracked files; the examples in `deploy/` use obviously fake values.

## Contact

Bug reports, questions and feature ideas: use the issue tracker (see [CONTRIBUTING.md](CONTRIBUTING.md)). For anything else that is not for a public issue, write to one of these addresses:

- kurt.brauchli@gmail.com
- kurt.brauchli@ipathnetwork.org

Security reports: please do not use these addresses or a public issue; follow [SECURITY.md](SECURITY.md).

## Acknowledgements

Thanks to Basys Data GmbH for supporting the project.

The third-party software iPath uses, with its licences, is listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Copyright

Copyright (c) 2026 Kurt Brauchli, MIT licence (see LICENSE).
