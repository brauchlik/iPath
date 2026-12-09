#!/usr/bin/env bash
# Builds the manual as a static site into .vitepress/dist.
#   DOCS_DOMAIN    public host name, for example docs.example.org (no default: the repository names no real host).
#                  Required when DOCS_BASE is "/". Written to dist/CNAME.
#   DOCS_BASE      path prefix (default "/"). Use e.g. /manual/ for a preview under a folder; then no domain and no CNAME.
#   DOCS_PUBLISH   1 = the clean copy for publication (no TODO lines, no draft banners, no open-points page).
#                  Default: 1 when DOCS_BASE is "/" (the real site), 0 otherwise (the review preview).
set -euo pipefail
cd "$(dirname "$0")"
export DOCS_BASE="${DOCS_BASE:-/}"
if [ "$DOCS_BASE" = "/" ]; then
  if [ -z "${DOCS_DOMAIN:-}" ]; then
    echo "Set DOCS_DOMAIN to the public host name, for example: DOCS_DOMAIN=docs.example.org ./build.sh" >&2
    exit 2
  fi
  export DOCS_PUBLISH="${DOCS_PUBLISH:-1}"
else
  export DOCS_PUBLISH="${DOCS_PUBLISH:-0}"
fi
[ -d node_modules ] || npm ci
if [ "$DOCS_PUBLISH" = "1" ]; then node scripts/prepare-publish.mjs; fi
rm -rf .vitepress/dist
npm run build
touch .vitepress/dist/.nojekyll
if [ "$DOCS_BASE" = "/" ]; then printf '%s\n' "$DOCS_DOMAIN" > .vitepress/dist/CNAME; fi
if [ "$DOCS_PUBLISH" = "1" ] && grep -rlE "TODO|Kurt|first draft" .vitepress/dist --include=*.html >/dev/null; then
  echo "STOP: the built site still contains review text." >&2; exit 1
fi
echo "Built .vitepress/dist (base $DOCS_BASE, domain ${DOCS_DOMAIN:-none}, publish $DOCS_PUBLISH)"
