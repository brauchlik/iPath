# iPath.Similarity (EXPERIMENTAL)

> **Experimental. Not deployed. Never tested with real data.**
> Do not run it against a real iPath database, and **do not expose its HTTP endpoint**
> (not through a reverse proxy, not on a network interface, not in a container with a published port)
> before a security review has been done. The review asked for in the SIM1 report (project archive) is still open.

A small stand-alone program that finds similar cases. It is a separate project: nothing in the iPath web host, the
`Dockerfile` or the deploy files references it, and it has no project reference to or from any other iPath project.
The web UI does not use it.

## What it does

Three commands (`dotnet run --project src/iPath.Similarity -- <command>`):

| Command | What it does |
|---|---|
| `serve` | Runs a local HTTP sidecar that stores one vector per case and kind (`description`, `assessment`) in a SQLite file (`sqlite-vec`) and answers nearest-neighbour searches. |
| `index` | Reads the iPath database (Sqlite or Postgres) and sends the text of every case to the running sidecar. Resumable. It takes no import lock: never run it during an import. |
| `evaluate` | Prints rank, neighbour agreement and near-duplicate numbers. With `--Evaluate:SpotCheckFile` it also writes a local HTML page that contains case text. |

The sidecar turns text into vectors by calling an OpenAI-compatible `/v1/embeddings` endpoint that you configure
(`Embedding:BaseUrl`, `Embedding:Model`, optional `Embedding:ApiKey`). **Case text leaves the process to that endpoint.**
Use only an endpoint you are allowed to send case text to. The URL must be https; plain http is accepted for a loopback
address only, with `Embedding:AllowInsecureHttp`.

## What exists for safety, and what that is worth

Present in the code: the listener is bound to loopback only and is checked after start; every request needs a bearer token
(minimum 16 characters, compared in constant time); a global rate limit; a request-size cap; text hashes are keyed
(HMAC) with a key kept outside the vector file; the data folder must not lie inside a git checkout; errors are
RFC 9457 and never echo case text; the secrets (token, hash key, API key, connection string) are refused on the command line.

Not done, on purpose or not yet:

- **No security review.** The checks above are the developer's own, covered by synthetic tests only.
- **The client cannot authenticate the sidecar.** `index` and `evaluate` send the token and case text to whatever listens on
  the configured loopback port; another local process that binds it first would receive them.
- **A vector file is derived case content.** It, and the spot-check page, are as sensitive as the cases themselves
  (vectors can leak information about the text). Keep them outside the repository and the files root, readable by one user.
- **Not tested** with a real iPath schema or database, a real embedding endpoint, the Postgres source path, or real volumes.
  The tests (`test/iPath.Similarity.Tests`) use hand-made, synthetic data.
- `sqlite-vec` is used at an alpha version (`0.1.7-alpha.2.1`).

## Configuration

Defaults are in `appsettings.json`. Everything else comes from user secrets, environment variables with the prefix
`IPATH_SIM_` (for example `IPATH_SIM_Sidecar__Token`) or `--Key value` arguments. Required for `serve`:
`Sidecar:Token`, `Sidecar:HashKey` (at least 32 characters), `Embedding:BaseUrl`, `Embedding:Model`.
Required for `index` and `evaluate`: `Source:Provider` and `Source:ConnectionString` (use a database role that may only read).
`Sidecar:DataFolder` defaults to a folder under the user's local application data.

## Endpoints (loopback, `Authorization: Bearer <token>`)

`POST /v1/vectors`, `DELETE /v1/vectors/{caseId}`, `POST /v1/search`, `GET /v1/entries`, `POST /v1/maintenance/compact`,
`GET /v1/status`. Answers carry case ids, kinds and scores, never case text.

## Before this can leave "experimental"

A security review of the sidecar and its client commands, a decision where the embedding endpoint runs and who may see
case text there, and a test run on a copy of a database that has been cleared for it.
