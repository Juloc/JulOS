#!/usr/bin/env bash
# Copies base's look kit (<base-repo>/src/Base.Ui/Kit) into src/JulOS.Frontend/wwwroot/kit/: tokens.css, kit.css, kit.js, icons.svg, the font with its licence and VERSION.
# The copy is base's, not ours (agent rule C-14): never edit it here, change it in base and run this script again. demo.html is left out (it is base's showcase, not needed to serve).
# Only the kit page(s) link it (wwwroot/approvals.html); the rest of JulOS keeps its own look.
# Usage: scripts/sync-kit.sh <path to the base repository>
set -euo pipefail
base="${1:?usage: scripts/sync-kit.sh <path to the base repository>}"
src="$base/src/Base.Ui/Kit"
here="$(cd "$(dirname "$0")/.." && pwd)"
dst="$here/src/JulOS.Frontend/wwwroot/kit"
for f in VERSION tokens.css kit.css kit.js icons.svg fonts/InterTightVariable.woff2 fonts/InterTight-OFL.txt; do
  [ -f "$src/$f" ] || { echo "Missing in base: $src/$f" >&2; exit 1; }
done
rm -rf "$dst"; mkdir -p "$dst/fonts"
cp "$src/VERSION" "$src/tokens.css" "$src/kit.css" "$src/kit.js" "$src/icons.svg" "$dst/"
cp "$src/fonts/InterTightVariable.woff2" "$src/fonts/InterTight-OFL.txt" "$dst/fonts/"
printf 'This folder is a copy of base look kit %s (Base.Ui/Kit), made by scripts/sync-kit.sh. It is base'"'"'s, not JulOS'"'"'s: do not edit it here, change it in base and copy again.\nIt is a stopgap until base ships the kit as a package (agent rule C-14). Font: Inter Tight, SIL Open Font License (fonts/InterTight-OFL.txt).\n' "$(cat "$src/VERSION")" > "$dst/FROM-BASE.txt"
echo "Kit $(cat "$src/VERSION") copied to ${dst#"$here/"}"
