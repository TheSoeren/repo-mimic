#!/usr/bin/env bash
# Builds the whole mod headless:
#   1. the mod DLL (dotnet)
#   2. stubs of the game classes the mod, REPOLib and the prefab need (tools/StubGen)
#   3. the enemy prefab and its asset bundle (Unity, batch mode)
#   4. build/: Mimic.dll + mimic.bundle
# Options:
#   --package  also write dist/Mimic-<version>.zip, a Thunderstore-style package: import it in r2modman
#              or Gale ("Import local mod"), send it to friends, or upload it to Thunderstore.
#   --deploy   also copy the build over the copy already imported into an r2modman profile
#              (R2_PROFILE, default "Default"), for quick testing. Import the zip once first.
# Environment: REPO_PATH (game folder), UNITY (editor binary), R2_PROFILE.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
game="${REPO_PATH:-$HOME/.steam/steam/steamapps/common/REPO}"
unity="${UNITY:-$HOME/Unity/Hub/Editor/6000.3.28f1/Editor/Unity}"
package=0; deploy=0
for a in "$@"; do
  case "$a" in
    --package) package=1 ;;
    --deploy) deploy=1 ;;
    *) echo "unknown option $a" >&2; exit 2 ;;
  esac
done

echo "== mod"
dotnet build "$here/Mimic.csproj" -c Release -nologo -v q -p:GamePath="$game"
mimic="$here/bin/Release/netstandard2.1/Mimic.dll"
repolib="$(find "$HOME/.nuget/packages/zehs.repolib" -path '*netstandard2.1/REPOLib.dll' | sort -V | tail -1)"

echo "== stubs"
roots=(EnemyParent Enemy EnemyHealth EnemyStateSpawn EnemyStateDespawn EnemyStateStunned EnemyStateInvestigate
       EnemyPlayerDistance EnemyOnScreen EnemyPlayerRoom EnemyVision EnemyNavMeshAgent EnemyRigidbody EnemyGrounded EnemyJump
       PhysGrabObject PhysGrabObjectCollider PhysGrabObjectImpactDetector NotValuableObject RoomVolumeCheck
       EnemySetup RarityPreset PhysAttribute Durability GrabForce PrefabRef)
args=(); for r in "${roots[@]}"; do args+=(--root "$r"); done
dotnet run --project "$here/tools/StubGen" -c Release -- --managed "$game/REPO_Data/Managed" \
  --out "$here/unity/Assets/GameStubs" --out-firstpass "$here/unity/Assets/Plugins/GameStubs" \
  --scan "$mimic" --scan "$repolib" "${args[@]}"

echo "== unity"
"$here/tools/import-assemblies.sh" "$game" "$mimic" "$repolib"
log="$here/build/unity.log"; mkdir -p "$here/build"
if ! "$unity" -batchmode -quit -nographics -projectPath "$here/unity" -buildTarget StandaloneWindows64 \
     -executeMethod Mimic.Editor.MimicBundleBuilder.Build -logFile "$log"; then
  grep -E "error CS|Exception|Error" "$log" | head -40 >&2
  echo "Unity failed; see $log" >&2; exit 1
fi

cp "$mimic" "$here/build/"
echo "== built: $(ls "$here/build" | grep -v log | tr '\n' ' ')"
if [ $package = 1 ]; then
  version="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["version_number"])' "$here/manifest.json")"
  zip="$here/dist/Mimic-$version.zip"; mkdir -p "$here/dist"; rm -f "$zip"
  python3 - "$zip" "$here/manifest.json" "$here/README.md" "$here/CHANGELOG.md" "$here/icon.png" "$here/build/Mimic.dll" "$here/build/mimic.bundle" <<'PY'
import os, sys, zipfile
with zipfile.ZipFile(sys.argv[1], "w", zipfile.ZIP_DEFLATED) as z:
    for f in sys.argv[2:]: z.write(f, os.path.basename(f))
PY
  echo "== packaged: $zip"
fi
if [ $deploy = 1 ]; then
  plugins="$HOME/.config/r2modmanPlus-local/REPO/profiles/${R2_PROFILE:-Default}/BepInEx/plugins"
  dest="$(dirname "$(find "$plugins" -name Mimic.dll -print -quit 2>/dev/null)")"
  if [ -z "$dest" ] || [ "$dest" = . ]; then echo "Mimic isn't in the r2modman profile yet: import dist/*.zip once (--package)." >&2; exit 1; fi
  # Replace, don't overwrite: a running game keeps reading the files it opened, so give it new files
  # (it picks them up on its next start) instead of changing the old ones under it.
  for f in Mimic.dll mimic.bundle; do
    cp "$here/build/$f" "$dest/.$f.new" && mv -f "$dest/.$f.new" "$dest/$f"
  done
  echo "== deployed to $dest (restart the game to load it)"
fi
