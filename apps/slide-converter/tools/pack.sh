#!/usr/bin/env bash
# Builds the installer of the slide converter with Velopack, on Linux (no Windows machine needed).
#
#   tools/pack.sh win   [version]   Windows x64: Setup.exe and a portable zip      -> Releases/win
#   tools/pack.sh linux [version]   Linux x64: an AppImage                         -> Releases/linux
#
# Needs the .NET SDK from global.json of the repository on the PATH. The Velopack tool `vpk` is installed once into
# the scratch folder (override with PACK_WORK). Nothing is signed (signing is CONV5); Windows shows the "unknown
# publisher" warning until then. The version defaults to <Version> of Directory.Build.props.
set -euo pipefail

target="${1:-}"
here="$(cd "$(dirname "$0")/.." && pwd)"
version="${2:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$here/Directory.Build.props" | head -1)}"
work="${PACK_WORK:-${TMPDIR:-/tmp}/slideconv-pack}"
vpk_version="1.2.161"   # the same as the Velopack package in Directory.Packages.props

case "$target" in
  win)   rid=win-x64;   main=SlideConverter.exe; icon="$here/src/SlideConverter.App/app.ico"; os='[win]'   ;;
  linux) rid=linux-x64; main=SlideConverter;     icon="$here/src/SlideConverter.App/app.png"; os='[linux]' ;;
  *) echo "usage: $0 win|linux [version]" >&2; exit 2 ;;
esac

mkdir -p "$work"
if [ ! -x "$work/vpk/vpk" ]; then
  dotnet tool install vpk --version "$vpk_version" --tool-path "$work/vpk" >/dev/null
fi

publish="$work/publish-$rid"
out="$here/Releases/$target"
rm -rf "$publish" "$out"
dotnet publish "$here/src/SlideConverter.App/SlideConverter.App.csproj" -c Release -r "$rid" --self-contained true \
  -p:Version="$version" -p:DebugType=none -o "$publish" -nologo -v q
find "$publish" -name '*.pdb' -delete

# vpk is built for an older runtime than the SDK's: let it roll forward.
DOTNET_ROLL_FORWARD=Major "$work/vpk/vpk" "$os" pack \
  --runtime "$rid" \
  --packId iPathSlideConverter \
  --packVersion "$version" \
  --packDir "$publish" \
  --mainExe "$main" \
  --packTitle "iPath Slide Converter" \
  --icon "$icon" \
  --outputDir "$out"

echo "Done -> $out"
ls -lh "$out"
