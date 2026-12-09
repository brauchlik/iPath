#!/usr/bin/env bash
# Builds the manual as a static site into .vitepress/dist.
#   DOCS_DOMAIN   public host name, for example docs.example.org (no default: the repository names no real host).
#                 Required when DOCS_BASE is "/". Written to dist/CNAME.
#   DOCS_BASE     path prefix (default "/"). Use e.g. /manual/ for a preview under a folder; then no domain and no CNAME.
set -euo pipefail
cd "$(dirname "$0")"
export DOCS_BASE="${DOCS_BASE:-/}"
if [ "$DOCS_BASE" = "/" ] && [ -z "${DOCS_DOMAIN:-}" ]; then
  echo "Set DOCS_DOMAIN to the public host name, for example: DOCS_DOMAIN=docs.example.org ./build.sh" >&2
  exit 2
fi
[ -d node_modules ] || npm ci
npm run build
touch .vitepress/dist/.nojekyll
if [ "$DOCS_BASE" = "/" ]; then printf '%s\n' "$DOCS_DOMAIN" > .vitepress/dist/CNAME; fi
echo "Built .vitepress/dist (base $DOCS_BASE, domain ${DOCS_DOMAIN:-none})"
