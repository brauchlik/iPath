# Wolverine generated code

Wolverine generates an adapter class per message handler (DI, the result guard, the save after the handler). That code is
**pre-generated and committed** under `src/iPath.Api/Internal/Generated/WolverineHandlers/`.

| Environment | `TypeLoadMode` | Effect |
|---|---|---|
| `Development` | `Dynamic` | Code is generated and compiled at runtime (needs `WolverineFx.RuntimeCompilation`). |
| everything else (`Production`, `Testing`, …) | `Static` | Only the committed types are used; a missing handler type fails the host at startup. |

The switch is in `Program.cs` (`CritterStackDefaults`). The integration tests run in the `Testing` environment, so
they run against the committed code.

Static mode alone does **not** detect stale code: a changed policy or middleware (for example a removed transaction
policy) still loads the old committed classes, and every behaviour test can stay green. Two things catch it:

- A changed handler **signature** breaks the build: the committed code no longer compiles.
- Everything else is caught by the **drift check** `HostTests.GeneratedCode_MatchesCommittedFiles`. It regenerates the
  code from the running test host (once per provider) and compares it file by file with the committed files. It is
  part of `dotnet test`.

## When to regenerate

After adding, removing or renaming a handler, changing a handler's signature, changing a policy, middleware or
code-generation setting in `InfrastructureSetup.ConfigureIPath`, or upgrading Wolverine (the generated code refers to
Wolverine internals). When in doubt, run the tests: the drift check fails if regeneration is needed.

## How

```powershell
cd src/iPath.Api
Remove-Item -Recurse -Force Internal/Generated    # drop files of removed handlers
dotnet run -- codegen write
```

`codegen write` builds the host but opens no database connection. The output does not depend on the database
provider (verified: generating with `Database__Provider=Postgres` gives byte-identical files).

To inspect without writing: `dotnet run -- codegen preview`.

Commit the regenerated files together with the handler change.
