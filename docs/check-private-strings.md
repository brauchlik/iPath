# Check for private strings

`tools/check-private-strings.sh` fails when a tracked text file contains something that must not be published: host names of real servers, personal paths, private addresses, keys. It reads only what git tracks, so build output and ignored files are not looked at.

## Run it

```bash
tools/check-private-strings.sh            # generic patterns, plus the private ones if IPATH_PRIVATE_PATTERNS is set
tools/check-private-strings.sh --show     # also prints the matching line (local use only)
```

Exit code 0: clean. 1: findings (the output lists `[rule] file:line`). 2: the script could not run (not a git checkout, unreadable pattern file, an invalid regular expression, a pattern file inside this repository).

## The generic part (always on)

These patterns are safe to publish and run everywhere, including CI without any secret:

| Rule | What it finds | Allowed |
|---|---|---|
| `home-directory` | `/home/<name>/`, `/Users/<name>/`, `C:\Users\<name>`, `/run/user/<number>` | the placeholders `<user>` and `<uid>` |
| `private-ipv4` | `10.x.x.x`, `172.16-31.x.x`, `192.168.x.x` as an address | network masks such as `172.16.0.0/12`; everything under `test/` (synthetic addresses); in `deploy/coturn/turnserver.conf.example` only the lines `denied-peer-ip=<address>-<address>` / `allowed-peer-ip=<address>-<address>` and the one comment that shows the `allowed-peer-ip` switch (the private ranges the relay must refuse); any other line of that file is still reported |
| `private-key` | a PEM `BEGIN ... PRIVATE KEY` header | the placeholder body `FAKE` used by tests |

`package-lock.json` files and `licenses/` are skipped: they carry other people's data.

The coturn exception is one awk filter in the script, not a path exclusion. `tools/check-private-strings-selftest.sh` proves it in a throw-away repository: the committed file is clean, and a stray `listening-ip`, a single `allowed-peer-ip` address, a range with a trailing remark or a `relay-ip` appended to it is reported.

## The private part (needs a pattern file)

Set `IPATH_PRIVATE_PATTERNS` to the path of a text file:

```bash
export IPATH_PRIVATE_PATTERNS=/path/to/private-patterns.txt
tools/check-private-strings.sh
```

- One extended regular expression (`grep -E`) per line, matched case-insensitively. Empty lines and lines starting with `#` are ignored.
- The file lives **outside this repository**, in the private data repository. The script refuses a pattern file inside this repository. Never copy a pattern, or a comment that explains one, into this repository.
- The output names the pattern by its number (`private-pattern-3`), the file and the line, never the matched text, so a log does not leak the value. Use `--show` only on your own machine.

What the pattern file should cover (categories, not values): the domains and host names of the real servers (test, demo, production); the company domain; personal e-mail addresses; the local user names and workspace paths of the people and agents working on the project; the names of the private containers, shares and buckets; the realm and client names of the real sign-in provider; the names of real people who appear in examples.

## The allow-list (public on purpose)

A few lines are public by decision and would match the private patterns: the acknowledgement sentence and the two personal contact addresses in `README.md`; the security address in `SECURITY.md` is listed too, so the list stays valid if that domain is ever added to the patterns. `tools/private-strings-allow.txt` lists them:

```text
<path><TAB><the exact text of the whole line>
```

- A finding of the **private part** is dropped only when its file and its whole line text equal an entry. A changed line, the same text in another file, or the same line a second time (each entry is used once) is reported as before. The generic rules never use the list.
- The list file itself is not scanned. Adding an entry is a decision of the maintainer: it publishes that line for good. Keep the list as short as it is.
- The script that builds the public tree repeats the check against its own copy of the list and refuses any entry it does not know.

## CI

A CI job without the pattern file runs the generic part only (the script prints that it did). The private part is run by whoever holds the pattern file, before a release and before the first publication.
