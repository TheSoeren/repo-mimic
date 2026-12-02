# Building Mimic

Developer notes. The player-facing description is `README.md`, which is also the Thunderstore page.

## How it fits into the game

- **One enemy, two forms.** `Enemy - Mimic` is a normal enemy prefab (physics body, health,
  grab, stun, navmesh, vision, hearing: the components every enemy shares), registered through REPOLib.
  It's an extra monster: the game's own enemy picker never chooses it. Instead, the host rolls
  `SpawnChance` once per level and spawns it on top of the normal enemies as soon as the level is ready.
- **Item form.** The enemy stays despawned. The brain, `MimicEnemy` on the prefab root, keeps running and
  hides a real valuable from the level's loot table at a valuable spot.
- **Player form.** The brain moves the body to the item's spot and lets `EnemyParent` spawn it.
  `MimicSkin` (also on the root) puts a copy of the victim's avatar on it. Death, the orb drop and
  despawning are the game's own.
- **Hearing.** The prefab carries the game's `EnemyStateInvestigate` in event-only mode. Its
  `onInvestigateTriggered` calls `MimicEnemy.OnInvestigate`, so no patch is needed.
- **Networking.** The host decides everything. Looks, lunges and voice lines are PUN RPCs on the
  enemy's PhotonView (form and death are buffered for late joiners). Voice clips travel as REPOLib
  `NetworkedEvent`s from the victim's own client.
- **Patches.** The voice recorder (it taps your own voice chat), keeping the mimic out of the game's
  enemy picker, and the `OnlyMimic` test option.

## Building

Everything builds headless on Linux:

```sh
tools/build.sh            # -> build/Mimic.dll + build/mimic.bundle
tools/build.sh --deploy   # also copies them to <game>/BepInEx/plugins/Mimic
```

You need:
- the .NET SDK;
- Unity **6000.3.28f1** (the game's version) with Windows Build Support;
- the game itself.

Override the paths with `REPO_PATH` and `UNITY`. The script runs four steps:

1. **`dotnet build`** compiles the mod against the game's assemblies (Assembly-CSharp publicized) and
   REPOLib from NuGet.
2. **`tools/StubGen`** writes stand-ins for the game's classes into `unity/Assets/GameStubs`. Unity won't
   attach components from a DLL named `Assembly-CSharp`, so the project compiles source stubs under the
   same names instead. A bundle refers to scripts by assembly and class name, so in the game the real
   classes load. Stubs exist only for the types the mod, REPOLib and the prefab use. Prefab
   components get their serialized fields, with the game's defaults read from its constructors. A field
   whose default can't be reproduced would be left out (`[NonSerialized]`), so the game keeps its own.
3. **`tools/import-assemblies.sh`** copies into the project:
   - the game's other DLLs (Photon and others), which the stubs use;
   - BepInEx, Harmony, REPOLib and `Mimic.dll`, so the prefab can hold the mod's components.
4. **Unity, in batch mode,** runs `MimicBundleBuilder.Build` (`unity/Assets/Editor`), which builds the
   prefab, the `EnemySetup` and the REPOLib `EnemyContent`, then exports `mimic.bundle`.

No game assets are copied into the repository: stubs, DLLs and the generated prefab are git-ignored.

## Testing in r2modman

Import `dist/Mimic-<version>.zip` once (Settings → Profile → Import local mod). After that,
`tools/build.sh --deploy` rebuilds and replaces the imported copy (profile `R2_PROFILE`, default
`Default`). Restart the game to load it; config changes apply without a restart.

## Publishing

Add an entry to `CHANGELOG.md`, run `tools/build.sh --package`, then upload `dist/Mimic-<version>.zip` at thunderstore.io (community
R.E.P.O.). Raise `version_number` in `manifest.json` for every upload.
