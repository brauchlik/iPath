#!/usr/bin/env bash
# Fails when a tracked text file contains something that must not be published.
#
#   tools/check-private-strings.sh            generic patterns, plus the private ones when IPATH_PRIVATE_PATTERNS is set
#   tools/check-private-strings.sh --show     also print the matching line (local use only: never in a shared CI log
#                                             when the private patterns are in use)
#
# Generic patterns (safe to publish, always checked): home-directory paths of a person, the numeric user directory
# of a Linux session, private IPv4 addresses (network masks such as 172.16.0.0/12 and the synthetic addresses in
# test/ are allowed), PEM private-key headers (the literal placeholder "FAKE" body used by tests is allowed).
#
# Private patterns: the file named by the environment variable IPATH_PRIVATE_PATTERNS. One extended regular
# expression per line, matched case-insensitively; empty lines and lines starting with # are ignored. The file
# lives outside this repository (in the private data repository); the script refuses a file inside the repository.
# The output names file, line and pattern number only, so the private values never reach a log.
#
# Allow-list: tools/private-strings-allow.txt names the few lines that are public on purpose (the acknowledgement and the
# contact addresses). Each entry is <path><TAB><exact text of the whole line>; only the private part honours it, only a line
# that equals an entry is let through (each entry once), and the allow-list file itself is not scanned. See docs/check-private-strings.md.
#
# Exit codes: 0 clean, 1 findings, 2 setup error (bad pattern file, not a git checkout).
set -uo pipefail

show=0
case "${1:-}" in
  "") ;;
  --show) show=1 ;;
  *) echo "usage: $0 [--show]" >&2; exit 2 ;;
esac

root=$(git rev-parse --show-toplevel 2>/dev/null) || { echo "not inside a git checkout" >&2; exit 2; }
cd "$root" || exit 2

# Lock files and vendored licence texts carry other people's data; they are not ours to rewrite.
skip=(':!*package-lock.json' ':!licenses/**')

findings=0

allow_file=tools/private-strings-allow.txt
use_allow=0

# Drops the "file:line:text" lines on stdin that the allow-list names exactly (same path, same whole line text).
filter_allowed() {
  [ -r "$allow_file" ] || { cat; return; }
  awk -v af="$allow_file" '
    BEGIN { while ((getline l < af) > 0) { sub(/\r$/, "", l); if (l == "" || l ~ /^#/) continue; i = index(l, "\t"); if (i > 1) ok[substr(l, 1, i - 1) "\t" substr(l, i + 1)]++ } }
    { p = index($0, ":"); f = substr($0, 1, p - 1); r = substr($0, p + 1); q = index(r, ":"); t = substr(r, q + 1); sub(/\r$/, "", t); k = f "\t" t; if (ok[k] > 0) ok[k]--; else print }'
}

# The relay's example config lists the private ranges it must refuse. ONLY those lines of that one file are let through the private-ipv4 rule: a
# denied-peer-ip / allowed-peer-ip line that is exactly "<address>-<address>", and the one comment line that shows the allowed-peer-ip switch. Any other
# line of the file (a listening-ip, a single address, a range with a trailing remark) is reported like anywhere else. tools/check-private-strings-selftest.sh shows it.
coturn_range_lines() {
  awk '{
    p = index($0, ":"); f = substr($0, 1, p - 1); r = substr($0, p + 1); q = index(r, ":"); t = substr(r, q + 1); sub(/\r$/, "", t)
    quad = "[0-9]+\\.[0-9]+\\.[0-9]+\\.[0-9]+"
    if (f == "deploy/coturn/turnserver.conf.example" &&
        (t ~ ("^(denied|allowed)-peer-ip=" quad "-" quad "$") ||
         t ~ ("^# add the line  allowed-peer-ip=" quad "-" quad "  \\(or the range of your LAN\\), which wins over the denied range\\. Remove it again afterwards\\.$"))) next
    print }'
}
line_filter=""

# report <label> <git grep args...>: runs git grep, prints file:line (and the line with --show).
report() {
  local label=$1; shift
  local out status
  out=$(git grep -nIE "$@" 2>&1); status=$?
  if [ "$status" -eq 1 ]; then return 0; fi
  if [ "$status" -ne 0 ]; then echo "check-private-strings: git grep failed for $label: $out" >&2; exit 2; fi
  if [ "$use_allow" -eq 1 ]; then out=$(printf '%s\n' "$out" | filter_allowed); [ -n "$out" ] || return 0; fi
  if [ -n "$line_filter" ]; then out=$(printf '%s\n' "$out" | "$line_filter"); [ -n "$out" ] || return 0; fi
  findings=1
  if [ "$show" -eq 1 ]; then
    printf '%s\n' "$out" | sed "s/^/[$label] /"
  else
    printf '%s\n' "$out" | cut -d: -f1,2 | sed "s/^/[$label] /"
  fi
}

# ---- generic part ----------------------------------------------------------------------------------------------
report home-directory -e '(^|[^A-Za-z0-9_<])/home/[A-Za-z_][A-Za-z0-9_.-]*/' \
                      -e '(^|[^A-Za-z0-9_<])/Users/[A-Za-z_][A-Za-z0-9_.-]*/' \
                      -e 'C:\\+Users\\+[A-Za-z_][A-Za-z0-9_.-]*' \
                      -e '/run/user/[0-9]+' -- . "${skip[@]}"

# Private IPv4 host addresses. Masks like 172.16.0.0/12 are the documented defaults; test/ uses synthetic addresses.
ip='(^|[^0-9A-Za-z_.-])(10\.[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,3}|192\.168\.[0-9]{1,3}\.[0-9]{1,3}|172\.(1[6-9]|2[0-9]|3[01])\.[0-9]{1,3}\.[0-9]{1,3})([^0-9/]|/(3[0-2]|2[5-9])|$)'
line_filter=coturn_range_lines
report private-ipv4 -e "$ip" -- . "${skip[@]}" ':!test/**' ':!Directory.Packages.props' ':!THIRD-PARTY-NOTICES.md'
line_filter=""

# PEM private-key header; the tests' placeholder body "FAKE" is not a key.
pem_out=$(git grep -nIE -e 'BEGIN [A-Z ]*PRIVATE KEY' -- . "${skip[@]}" 2>/dev/null | grep -vE 'PRIVATE KEY-----\\nFAKE\\n' || true)
if [ -n "$pem_out" ]; then
  findings=1
  if [ "$show" -eq 1 ]; then printf '%s\n' "$pem_out" | sed 's/^/[private-key] /'; else printf '%s\n' "$pem_out" | cut -d: -f1,2 | sed 's/^/[private-key] /'; fi
fi

# ---- private part ----------------------------------------------------------------------------------------------
if [ -n "${IPATH_PRIVATE_PATTERNS:-}" ]; then
  file=$IPATH_PRIVATE_PATTERNS
  [ -r "$file" ] || { echo "IPATH_PRIVATE_PATTERNS is set but the file is not readable" >&2; exit 2; }
  real=$(realpath "$file")
  case "$real/" in
    "$root"/*) echo "the private pattern file must live outside this repository" >&2; exit 2 ;;
  esac
  n=0
  while IFS= read -r pattern || [ -n "$pattern" ]; do
    pattern=${pattern%$'\r'}
    case "$pattern" in ''|'#'*) continue ;; esac
    n=$((n + 1))
    use_allow=1
    report "private-pattern-$n" -i -e "$pattern" -- . "${skip[@]}" ":!$allow_file"
    use_allow=0
  done < "$file"
  echo "check-private-strings: $n private pattern(s) checked" >&2
else
  echo "check-private-strings: IPATH_PRIVATE_PATTERNS is not set: generic patterns only" >&2
fi

if [ "$findings" -ne 0 ]; then
  echo "check-private-strings: FAILED (see docs/check-private-strings.md)" >&2
  exit 1
fi
echo "check-private-strings: clean" >&2
exit 0
