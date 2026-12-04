#!/usr/bin/env bash
# Fails when a tracked text file points at a repository file that does not exist:
#   1. a relative Markdown link  [text](path)  in a .md file (the #anchor and ?query are ignored);
#   2. a path such as docs/<name>.md, deploy/<name>.yml or apps/<app>/README.md written in any tracked text file (in backticks or bare).
# Only what git tracks is looked at, so the check can run in any clone. Exit 0: all targets exist. 1: broken pointers. 2: not a git checkout.
# Use it after files were moved or deleted; docs/check-private-strings.md explains the sister script for private strings.
set -u

root=$(git rev-parse --show-toplevel 2>/dev/null) || { echo "check-doc-links: not a git checkout" >&2; exit 2; }
cd "$root" || exit 2

# Generated or foreign content: other people's links and paths.
skip='(^|/)\.git(ignore|attributes)$|(^|/)package-lock\.json$|^licenses/|^ui/public/vendor/|^THIRD-PARTY-NOTICES\.md$|(^|/)node_modules/|\.min\.js$'
roots='docs|deploy|apps|tools'
broken=0

exists() { [ -e "$1" ]; }
# A path written in a file may be relative to the repository root or to the project folder it belongs to
# (a workflow says tools/pack.sh for apps/slide-converter/tools/pack.sh): accept any tracked file or folder that ends with it.
exists_near() { exists "$1" || git ls-files -- "*/$1" "$1" | grep -q .; }
# Files that exist only on a machine, by design (never tracked).
untracked_by_design='(^|/)google-services\.json$|(^|/)ipath\.env$'

report() { echo "[broken-link] $1:$2 -> $3"; broken=$((broken + 1)); }

# 1. Markdown links
while IFS= read -r file; do
  dir=$(dirname "$file")
  while IFS=: read -r line target; do
    target=${target%%#*}; target=${target%%\?*}
    [ -z "$target" ] && continue
    case "$target" in http:*|https:*|mailto:*|/*|*'<'*|*'{'*|*'$'*) continue ;; esac
    path=$(realpath -m --relative-to="$root" "$dir/$target")
    exists "$path" || report "$file" "$line" "$target"
  done < <(grep -noE '\]\([^) ]+\)' "$file" | sed -E 's/^([0-9]+):\]\((.*)\)$/\1:\2/')
done < <(git ls-files '*.md' | grep -Ev "$skip")

# 2. Repository paths written out in text
while IFS= read -r hit; do
  file=${hit%%:*}; rest=${hit#*:}; line=${rest%%:*}; path=${rest#*:}
  echo "$file" | grep -Eq "$skip" && continue
  case "$path" in *'<'*|*'*'*|*'{'*|*'$'*|*'...'*) continue ;; esac
  path=$(echo "$path" | sed -E 's/[^A-Za-z0-9_\/-]$//')
  exists_near "$path" || echo "$path" | grep -Eq "$untracked_by_design" || report "$file" "$line" "$path"
done < <(git grep -nIoE "(^|[^A-Za-z0-9_./-])($roots)/[A-Za-z0-9_./<>*-]+(\.(md|sh|ps1|yml|yaml|json|html|css|conf|example)|docs/[A-Za-z0-9_./-]*/)($|[^A-Za-z0-9_])" -- . \
  | grep -Ev "^($skip)" | sed -E "s/^([^:]+):([0-9]+):[^A-Za-z0-9_.\/-]?(.*)$/\1:\2:\3/")

if [ "$broken" -gt 0 ]; then
  echo "check-doc-links: $broken broken pointer(s)" >&2
  exit 1
fi
echo "check-doc-links: clean"
