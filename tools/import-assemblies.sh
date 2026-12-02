#!/usr/bin/env bash
# Puts the DLLs the Unity project needs into unity/Assets (all git-ignored):
#  - GameAssemblies: the game's own assemblies except Assembly-CSharp (Unity can't use a DLL with that
#    name; tools/StubGen writes stand-ins instead). Referenced by the stubs: Photon, Localization, ...
#  - ModAssemblies: BepInEx, Harmony, REPOLib and this mod's Mimic.dll, so the prefab can carry the
#    mod's components and REPOLib's EnemyContent. Never referenced by project code.
# Usage: tools/import-assemblies.sh <REPO game folder> <Mimic.dll> <REPOLib.dll>
set -euo pipefail
game="$1"; mimic="$2"; repolib="$3"
root="$(cd "$(dirname "$0")/.." && pwd)/unity/Assets"
managed="$game/REPO_Data/Managed"
[ -f "$managed/Assembly-CSharp.dll" ] || { echo "No game assemblies in $managed" >&2; exit 1; }

meta() { # file autoReferenced
  local guid; guid="$(printf 'mimic-repolib/%s' "$(basename "$1")" | md5sum | cut -c1-32)"
  local explicit=1; [ "$2" = 1 ] && explicit=0
  cat > "$1.meta" <<META
fileFormatVersion: 2
guid: $guid
PluginImporter:
  externalObjects: {}
  serializedVersion: 3
  iconMap: {}
  executionOrder: {}
  defineConstraints: []
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: $explicit
  validateReferences: 0
  platformData:
    Any:
      enabled: 1
      settings: {}
  userData:
  assetBundleName:
  assetBundleVariant:
META
}

copy() { # src destdir autoReferenced; only rewrites changed files, so Unity reimports only those
  local dest="$2/$(basename "$1")"
  if ! cmp -s "$1" "$dest"; then cp "$1" "$dest"; fi
  meta "$dest" "$3"
}

mkdir -p "$root/GameAssemblies" "$root/ModAssemblies"
if [ ! -f "$root/GameAssemblies/.imported" ]; then
  for dll in "$managed"/*.dll; do
    case "$(basename "$dll")" in
      Assembly-CSharp.dll|Assembly-CSharp-firstpass.dll) continue ;;
      mscorlib.dll|netstandard.dll|System.dll|System.*.dll|Mono.*.dll|UnityEngine.dll|UnityEngine.*Module.dll) continue ;;
    esac
    copy "$dll" "$root/GameAssemblies" 1
  done
  touch "$root/GameAssemblies/.imported"
fi
# BepInEx and Harmony from the NuGet cache (the mod build restored them), not from a game install
nuget="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
newest() { find "$nuget/$1" -path "$2" 2>/dev/null | sort -V | tail -1; }
bepinex="$(newest bepinex.baselib '*/lib/netstandard2.0/BepInEx.dll')"
harmony="$(newest harmonyx '*/lib/net45/0Harmony.dll')"
[ -n "$bepinex" ] && [ -n "$harmony" ] || { echo "BepInEx/HarmonyX not in $nuget: run dotnet build first" >&2; exit 1; }
copy "$bepinex" "$root/ModAssemblies" 0
copy "$harmony" "$root/ModAssemblies" 0
copy "$repolib" "$root/ModAssemblies" 0
copy "$mimic" "$root/ModAssemblies" 0
