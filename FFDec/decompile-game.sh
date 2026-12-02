#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUT_DIR="${1:-$SCRIPT_DIR/source}"
EXPORT_MODE="${FFDEC_EXPORT_MODE:-script}"
VERSION_URL="https://game.aq.com/game/api/data/gameversion"
GAMEFILES_BASE="https://game.aq.com/game/gamefiles"

for cmd in curl python3; do
    if ! command -v "$cmd" >/dev/null 2>&1; then
        echo "Error: required tool '$cmd' not found in PATH." >&2
        exit 1
    fi
done

if [[ ! -x "$SCRIPT_DIR/ffdec.sh" ]]; then
    echo "Error: FFDec launcher not executable at $SCRIPT_DIR/ffdec.sh" >&2
    exit 1
fi

tmp_dir="$(mktemp -d)"
cleanup() {
    rm -rf "$tmp_dir"
}
trap cleanup EXIT

echo "Fetching AQW gameversion from $VERSION_URL..."
version_json="$(curl -fsSL "$VERSION_URL")"
sfile="$(printf '%s' "$version_json" | python3 -c '
import json, os, sys
data = json.load(sys.stdin)
name = str(data.get("sFile", "")).strip()
if not name or "/" in name or "\\" in name or ".." in name or os.path.basename(name) != name:
    raise SystemExit(f"Invalid sFile in gameversion response: {name!r}")
print(name)
')"

swf_path="$tmp_dir/$sfile"
echo "Downloading $GAMEFILES_BASE/$sfile..."
curl -fsSL "$GAMEFILES_BASE/$sfile" -o "$swf_path"

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR"

echo "Decompiling ($EXPORT_MODE) into $OUT_DIR..."
"$SCRIPT_DIR/ffdec.sh" -export "$EXPORT_MODE" "$OUT_DIR" "$swf_path"
echo "Done: decompiled $sfile into $OUT_DIR"
