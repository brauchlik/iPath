# Security policy

## Reporting a vulnerability

Please report a vulnerability **privately by e-mail**, and only that way, to:

security@ipathnetwork.org

Do **not** open a public issue, a pull request or a discussion for a vulnerability.

### What to include

- which part is affected (see "Scope" below) and its version or commit (the About page of the web UI shows it)
- what you found and what an attacker could do with it
- steps to reproduce it, or a proof of concept that does no harm
- how you would like to be credited, if at all

**Do not send patient data, real case content, credentials or tokens**, in the first message or later. Use invented data to show the problem. If a report cannot be reproduced without real content, say so and we will find another way.

### What to expect

You get an acknowledgement of your report. iPath is maintained by one person, so there is no guaranteed response or fix time. We will tell you what we decide, fix real problems in the current version, and credit you in the release notes unless you prefer otherwise. Please give us a reasonable time to fix a problem before you publish details.

## Supported versions

Only the current `main` branch and the latest tagged release of each part receive security fixes.

## Scope

In scope: the server (the ASP.NET Core API), the web UI it serves, the mobile app and the Slide Converter, as published in this repository.

Out of scope: a server somebody else runs and its settings (report that to its operator), third-party software iPath uses (report it to its authors; if iPath uses it in an unsafe way, that is in scope), and attacks that need physical access to an unlocked device or administrator rights that already allow the same thing.

## Privacy by design

iPath stores no patient names: cases are described without them. Slides are converted on the user's own PC by the Slide Converter before upload, so the original slide files never leave it.
