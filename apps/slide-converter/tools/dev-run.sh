#!/usr/bin/env bash
# Starts the converter's page and host in a browser (no window system, no WebView2 needed), for trying the screens.
# Real engines are optional: set SLIDECONV_VIPS, SLIDECONV_VIPSHEADER, SLIDECONV_JAVA and SLIDECONV_BFJAR to
# programs you installed yourself. Use public sample slides only, never patient data.
#   tools/dev-run.sh [port]      then open http://127.0.0.1:<port>/  (default 8765)
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
dotnet run --project "$here/src/SlideConverter.App/SlideConverter.App.csproj" -- --dev-http "${1:-8765}"
