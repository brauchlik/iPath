#!/usr/bin/env bash
# Checks the pinned engine list (src/SlideConverter.App/engines.json) against the real servers: every address must
# answer 200 and report the pinned size. Run it when you change engines.json (a typo in an address is otherwise only
# found by the first user). It downloads nothing but the headers. Add --hash to also download each file and check its SHA-256.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
python3 -I - "$here/src/SlideConverter.App/engines.json" "${1:-}" <<'PY'
import hashlib, json, sys, urllib.request
manifest = json.load(open(sys.argv[1]))
failed = False
for c in manifest["components"]:
    req = urllib.request.Request(c["url"], method="HEAD")
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            size = int(r.headers.get("Content-Length", "-1"))
    except Exception as e:
        print(f"FAIL {c['id']}: {e}"); failed = True; continue
    ok = size == c["size"]
    print(("ok   " if ok else "FAIL ") + f"{c['id']} {c['version']}: {size} bytes (pinned {c['size']})")
    failed |= not ok
    if sys.argv[2] == "--hash":
        h = hashlib.sha256()
        with urllib.request.urlopen(c["url"], timeout=600) as r:
            while chunk := r.read(1 << 20):
                h.update(chunk)
        same = h.hexdigest() == c["sha256"].lower()
        print(("ok   " if same else "FAIL ") + f"{c['id']} sha256")
        failed |= not same
sys.exit(1 if failed else 0)
PY
