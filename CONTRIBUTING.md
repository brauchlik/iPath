# Contributing

Thank you for your interest in iPath.

## Bug reports, questions, ideas

Issues are welcome: use the templates under "New issue". Tell us the version or commit (the About page of the web UI shows it), what you did and what happened.

For a **security problem** do not open an issue: follow [SECURITY.md](SECURITY.md).

## Pull requests

Please **open an issue first** and describe what you want to change, so that we can agree on it before you spend time on code. Pull requests without a matching issue may be closed.

## Build and test

The commands are in the [README](README.md#build-and-test); [docs/testing.md](docs/testing.md) explains the test runs. A change should come with a test for what it does, and `dotnet build`, the .NET tests and, for the web UI and the mobile app, `npm run lint`, `npx vitest run` and `npm run build` should pass. [docs/ground-rules.md](docs/ground-rules.md) describes the architecture and code conventions.

## Rules that matter

- **No real patient data and no real case content** in issues, pull requests, tests, fixtures, screenshots or logs. Use invented data.
- **No secrets**: no passwords, keys, tokens or connection strings, and no names or addresses of real servers. Settings come from environment variables or untracked files; examples use obviously fake values.
- **Run the private-strings check** before you send a change: `tools/check-private-strings.sh`. It fails when a tracked file contains something that should not be published (home directory paths, private IP addresses, key headers). It is described in [docs/check-private-strings.md](docs/check-private-strings.md).

## Licence

iPath is released under the [MIT licence](LICENSE). By sending a contribution you agree that it is published under that licence.
