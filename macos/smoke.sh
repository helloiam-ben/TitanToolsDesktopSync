#!/usr/bin/env bash
set -euo pipefail
app="${1:?Pass the staged app bundle}"
fixture="$(mktemp -d)"
trap 'rm -rf "$fixture"' EXIT
exporter="$app/Contents/MacOS/TitanToolsExport"
mkdir -p "$fixture/SavedVariables"
save="$fixture/SavedVariables/TitanTools.lua"
cat >"$save" <<'EOF'
TitanToolsProfessionCache = { ["version"]=1, ["owners"]={["Player-1"]={["name"]="Sample Smith",["skills"]="165:63:75",["skillsSeen"]=1700000000,["professions"]={[165]={["revision"]=100,["digest"]="113252308",["ids"]={2149}}}}},["skills"]={["relay-a"]={["name"]="Demo Angler",["csv"]="356:45:75",["seen"]=1700000100}} }
TitanToolsData = { ["lootHistory"]={{["item"]="item:2318",["winner"]="Sample Smith"}} }
EOF
touch -t 202501010101 "$save"
"$exporter" profiles "$save" >"$fixture/profiles.json"
"$exporter" export "$save" Player-1 owned >"$fixture/upload.json"
"$exporter" export "$save" Player-1 guild >"$fixture/guild.json"
mkdir -p "$fixture/no-recipes/SavedVariables"
no_recipes="$fixture/no-recipes/SavedVariables/TitanTools.lua"
cat >"$no_recipes" <<'EOF_NO_RECIPES'
TitanToolsProfessionCache = { ["version"]=1, ["owners"]={["Player-1"]={["name"]="Sample Smith",["skills"]="356:45:75",["skillsSeen"]=1700000000}} }
TitanToolsData = { ["lootHistory"]={{["item"]="item:2318",["winner"]="Sample Smith"}} }
EOF_NO_RECIPES
touch -t 202501010101 "$no_recipes"
"$exporter" export "$no_recipes" Player-1 owned >"$fixture/no-recipes.json"
python3 - "$fixture" <<'PY'
import base64
import json
import sys
from pathlib import Path

root = Path(sys.argv[1])
profiles = json.loads((root / "profiles.json").read_text())
assert profiles == [{"id": "Player-1", "name": "Sample Smith"}], profiles
upload = json.loads((root / "upload.json").read_text())
raw = base64.b64decode(upload["recipes"].split(".")[4])
assert raw.decode() == "TitanTools\tGuildRecipes\t1\nSample Smith\t165\t2149"
own = {"character":"Sample Smith", "profession":165, "skill":63, "max":75, "seen":1700000000000}
relay = {"character":"Demo Angler", "profession":356, "skill":45, "max":75, "seen":1700000100000}
assert upload["skills"] == [own], upload
guild = json.loads((root / "guild.json").read_text())
assert guild["skills"] == [relay, own], guild
empty = json.loads((root / "no-recipes.json").read_text())
assert empty["recipes"] is None and len(empty["skills"]) == 1 and empty["loot"], empty
loot = base64.b64decode(upload["loot"])
loot = bytes((byte - 37 - (index + 1) % 157) % 256 for index, byte in enumerate(loot))
assert b"|item:2318|Sample Smith|" in loot
PY
if "$exporter" export "$save" unknown owned >/dev/null 2>&1; then
    printf 'Exporter accepted a mismatched character.\n' >&2
    exit 1
fi
"$app/Contents/MacOS/TitanToolsDesktopSync" --self-test
