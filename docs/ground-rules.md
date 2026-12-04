# Ground rules

Every sprint follows these rules. A sprint's lessons can change them; changes are made here before the next sprint starts.

## Architecture

- **Layers:** `Domain` → `Application` → `Infrastructure` (EF Core, mail, …) → `Api` (host). Dependencies point inwards only.
  Domain has no EF, ASP.NET or Wolverine references.
- **Host:** plain ASP.NET Core, **Minimal API** endpoints. No Aspire. UI and API are served from the same site; the API lives under `/api`.
- **Use cases:** one request record + one Wolverine handler per command or query. Endpoints only map HTTP to the request and call
  `IMessageBus.InvokeAsync<TResponse>(request, ct)`. No service classes that bundle several use cases.
- **Wolverine as mediator only** (the maintainer, 2026-10-30, "option B"): `InvokeAsync` for use cases, plus **in-memory** local queues for things
  that may be lost (UI push, cache invalidation). **No Wolverine persistence:** no message tables, no EF outbox, no durable queues.
  **Not used:** Wolverine.HTTP, external brokers, Marten. iPath is one process and can tolerate a rare lost in-memory message.
- **Wolverine conventions must be visible:** generated code is **pre-generated and committed** (static type load mode outside
  development). Middleware and policies are registered in **one place**, kept to a short list. A **drift check** in the test run
  fails when the committed generated code no longer matches what the configuration produces.
- **Wolverine stays in Infrastructure and Api.** Application may use `Microsoft.EntityFrameworkCore` (no providers) and
  `Microsoft.Extensions.Identity.Stores` (the Identity `User` lives there), but no Wolverine package and no ASP.NET Core.
  Handlers decide; Api endpoints only handle cookies and redirects. Queries vs commands and similar distinctions are applied by policies, not by attributes on handlers.
  Service registrations are separate from the Wolverine options (`AddInfrastructure` vs `ConfigureIPath`).
- **Handlers never call `SaveChangesAsync`**; the transaction middleware (or one policy) saves and commits. **No failure `Result` after the first
  mutation**: validate and check first, then mutate. Command handlers don't use `ExecuteUpdate`/`ExecuteDelete` (they bypass audit,
  stamping and the guard) and don't cascade messages. Notifications after a commit are raised from `AppDbContext` after a successful save.
- **Databases:** Sqlite and Postgres, both supported from day one. Migrations for both are maintained together; every integration
  test runs against both.

## Code

- .NET 10, C# latest, nullable enabled, warnings as errors.
- `var` wherever the type is inferable. File-scoped namespaces, records for DTOs and immutable shapes, primary constructors for simple
  injection. No `#region`.
- Comments only where the code cannot say it: a non-obvious why, an invariant, a deliberate deviation. No commented-out code,
  no unowned `TODO`. XML docs only on API surface other teams consume.
- Expected/business failures are `Result<TValue, TError>`; exceptions only cross boundaries. Every HTTP error is RFC 9457
  `ProblemDetails`, via one registered global exception handler and one `Result` → HTTP mapping.
- `CancellationToken` on every async path, threaded through. Never `.Result` or `.Wait()`.
- Time comes from an injected `TimeProvider`, never `DateTime.UtcNow`.
- Structured logging (Serilog). Never interpolate into a log message; secrets, tokens and personal data never reach a log sink.
  **Message payloads are never logged**, including by Wolverine on handler failure (log the message type only).
- OpenTelemetry is an optional switch (configuration), off by default; the app runs without it.
- **Hosting:** one process on an Ubuntu VM behind nginx, with TLS terminated at nginx. Forwarded headers are honoured only from
  configured proxies. Cookies are always `Secure`. Every address the app hands out is built from `App:PublicBaseUrl`, never from the request.
- **Security responses never reveal whether an account exists:** the same status, body and timing for known and unknown addresses.
  Rate limits are keyed on the endpoint and the real client, never on the raw path.
- **Every decision about a target account uses the authorizer's "can act" rule** (guards, grant, any "act on this user" command),
  never a single field such as `Status`.
- **No mail except the confirm mail, and no alert to others, before an address is confirmed.**
- **Session-state gates** (such as the terms gate) apply to signed-in endpoints only; anonymous endpoints stay reachable.
- **Development-only commands** have two independent guards (the environment name and a loopback `App:PublicBaseUrl`); files with
  development secrets are never published.
- **Gate keys:** a request that takes several keys takes them in one fixed order (account, then community). A use case that writes a
  per-account row runs under the account's key.

## Data

- Every entity has `CreatedOn`, `CreatedBy`, `ModifiedOn`, `ModifiedBy`, set on save (not by hand). Exception: append-only tables
  (e.g. the audit log) carry their own who/when.
- Timestamps are `DateTimeOffset` in UTC. On Sqlite they are stored in a form EF can compare and order (e.g. a binary/ticks converter).
- Postgres names are snake_case. EF migrations run at startup behind one switch (default on).
- Sqlite runs in WAL mode with one explicit busy timeout.
- Domain events stay internal. Explicit mappings decide what becomes an audit entry, a job, or (later) a UI event.
- **Audit rows are written in `SaveChanges`**, mapped from the domain events, in the same transaction as the business change.
  They never go through a queue.
- **Work that must not be lost** (mail, later long jobs such as WSI conversion) uses **our own small job table**:
  - The job row is an ordinary EF entity, saved in the same transaction as the business change.
  - After the commit, a channel wakes the worker; the worker also polls, so a lost wake-up only delays.
  - One DI scope per job, retry with backoff, a permanent failure state, unfinished jobs picked up at startup.
  - Old rows deleted by the daily cleanup.
  - One shared, generic worker; no per-job copies.
  - A running job keeps its lease alive with a heartbeat and is cancelled if it loses the lease. An interrupted attempt (shutdown,
    lease release, startup recovery) does not count as an attempt. A failed attempt never commits the handler's partial changes.
  - A database that is only busy or briefly unavailable (Sqlite's write lock, a Postgres connection or timeout or deadlock) never fails a job: when it stops a claim, a load or a failure marking, the round ends, the job stays as it is (no attempt counted), and the next wake-up or poll tries again; if the claim was saved but the answer was lost, the job waits for its lease and is then released without counting. `DbExceptions.IsTransient` is the one test: Npgsql's own transient flag plus the few cases it does not flag (57014, a bare timeout), and never a cancellation; errors that fail the same way on a retry (constraint, data, syntax, permission, protocol) still fail the job.
  - `LastError` stores only safe text (the type name, or the message of an explicitly safe job exception), never raw exception messages.
  - Delivery is at least once.
- Work that can be rebuilt (thumbnails) gets no queue: it is computed on demand. UI push and cache invalidation use in-memory queues
  and may be lost.
- **Write transactions stay short:** expensive CPU work (hashing, rendering) happens before the transaction opens. Decisions that
  depend on data ("is this account taken over?") are made, or re-checked, **inside** the transaction that acts on them.
- The audit log is append-only and kept indefinitely (for now). It is its own table, separate from technical logs.

## Tests

- xUnit; names `MethodName_Scenario_ExpectedBehavior`; `[Theory]` + `[InlineData]` instead of duplicated facts; one behavior per test.
- NSubstitute; FluentAssertions pinned to `[7,8)` (v8+ needs a commercial licence).
- **Handlers are tested through the host** (WebApplicationFactory + Wolverine), never by calling the handler method directly, so the
  conventions are tested too. Pure domain logic may have plain unit tests.
- Postgres via Testcontainers (Docker or Podman); Sqlite via a file or in-memory connection. The same integration tests run against both.
- Every convention claim has a test that **fails when the convention is broken**, not one that passes for another reason.
- Time is a `FakeTimeProvider` in tests; assert exact timestamps. `Advance` runs the timer callbacks, and the continuations they release, on the calling thread: never call it while that thread holds a database transaction (on Sqlite the woken worker waits for the lock its own caller holds, until the busy timeout).
- **Every test has a hard timeout**, and every wait inside a test is bounded. A hang must fail within minutes.
- A known flaky test is fixed, not left alone; turn "can't reproduce" into a deterministic failure first.
- Long-running operations (imports, cleanups) are tested against a **concurrent user action** where that matters.
- When a database constraint backs up a code check, the test asserts the **code's** error code, so the two can be told apart.
- Authorization tests are checked against the real endpoint table, so every mapped endpoint has matrix rows.
- **Each UI flow has one test driven only by API answers** (ids, versions, links taken from responses), never by the test's own setup.
- Guards ("last admin", …) use the same "can act" rule as the authorizer and cover every command that can remove that ability.

## Process

- One branch per sprint (`sprint/a1`, …), merged after review.
- **Sprint briefs, reports and reviews are written outside this repository**, in the project's internal archive (not in `docs/`).
  Code comments and docs here quote a rule table as "see the <SPRINT> report (project archive)"; the rule itself is in the code and its tests.
- `dotnet build` (warnings as errors) and `dotnet test` must pass before a sprint is handed in.
- **Proportionate care** (the maintainer, 2026-10-31: iPath is neither a financial product nor a million-user site):
  - Accounts, sign-in, permissions and personal data keep the full loop, including a deliberate-break round.
    Exception (the maintainer 21 Nov): the authorization matrix runs about four actors per endpoint on Sqlite and a sample of about 20 endpoints on Postgres, and the write theories of the case rules use 12 state-and-role rows (`CaseAccessTests` keeps all); one solid test per rule (the TEST2 report (project archive)).
  - Elsewhere (UI layout, texts, dev scripts, admin conveniences): review and tests, but breaks only where a rule protects something.
  - One test run per check. Three clean runs only before a merge, or when a run fails without a known cause; keep the full log of
    every failed run.
  - Integration tests: the full suite on Sqlite for each check, and the full suite on Postgres before a merge. Both databases stay
    supported, with their own migrations.
    The commands (check run, merge run, the explicit volume tests, the slowest-tests report) are in `docs/testing.md`.
  - UI: one full Playwright run in Chromium per check, plus Firefox before a merge. Widths and dark mode are shown by screenshots for
    the design review, not tested at every check.
  - Sprint documents stay short: what was built, what was not verified, questions for the maintainer. Build nothing speculative.
- **Parallel worktrees never use `git stash`**: `refs/stash` is shared by all worktrees of a repo, so one developer's `pop` takes
  another's entry (happened in P1b/UI P1). Use a temporary commit or a patch file instead. Each parallel e2e run uses its own ports.
- **Sprint worktrees live in a sibling folder of the checkout** (for example `../ipath-worktrees/<sprint>`), one folder per sprint,
  removed after the merge. The main checkout stays where it is.
- **UI work**: read docs/design first; pages compose the shared components; a new pattern goes into the catalog (`/dev/design`) first.
