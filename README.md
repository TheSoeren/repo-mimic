# Mimic

**A new monster for R.E.P.O. It hides among the loot, eats whoever picks it up, and then walks
among you wearing their face and speaking with their voice.**

## What it does

### The disguise
The mimic hides as a real valuable, somewhere valuables normally spawn. It looks, sells and breaks
like any other piece of loot, and nothing gives it away until someone picks it up.

Grab it, and it starts to **thrash in your hands**. A moment later it tears itself free and leaps
at your face.

- **If the bite kills you,** the mimic becomes you.
- **If you survive,** it scurries away and hides again, as a different item, somewhere far from
  everyone.

### The impostor
Wearing its victim's body, the mimic rejoins the team:

- It has their **avatar, colours, cosmetics and name tag**, and runs as fast as they did.
- It **talks with their voice**, using real lines its victim said over voice chat this level.
- It **acts like a teammate**: it follows the group, keeps its distance and listens for noises.
- It is patient. Once someone wanders off alone, out of sight of the others, it attacks them,
  and a kill gives it a new face.

Fight back, and it runs off to hide as loot again, keeping any damage you dealt. It's too heavy to
carry off unless several strong players grab it together. Kill it, and it drops an orb like any
other monster.

### How to survive
- Be suspicious of loot that wasn't there before.
- Keep track of who's actually still alive.
- Don't wander off alone with someone who's suddenly very quiet, or a bit *too* chatty.

## Installation

Install with **r2modman** or **Gale**. REPOLib and BepInEx are installed automatically.

**Everyone in the lobby needs the mod,** and the same version of it.

## Multiplayer

The host's settings decide everything about the monster: how often it spawns, how it behaves and
how much damage it does. Each player's voice settings (`ShareMyVoice`, `VoiceVolume`) are their own.

## Voice chat and privacy

To imitate you, the mimic needs your voice. While you play, the mod keeps short clips of what you
say over voice chat **in memory only**: nothing is saved to disk, and the clips are discarded at
the end of each level. The clips leave your computer only if a mimic kills you. Then they're sent
to the other players in the lobby so the mimic can speak as you.

Don't want that? Set `ShareMyVoice = false`. The mimic still wears your body, but it stays silent.

## Configuration

Edit the config in your mod manager (**Config editor** → `mimic.repolib.cfg`). Changes apply while
the game is running.

### Spawning
| Setting | Default | |
|---|---|---|
| `SpawnChance` | 0.5 | Chance (0–1) that a level gets a mimic, on top of the normal monsters. |

### Behaviour
| Setting | Default | |
|---|---|---|
| `DisguiseDamage` | 35 | Damage of the bite in item form (players have 100 health). Only a kill lets it take the victim's form. |
| `ShakeTime` | 1 | Seconds it thrashes in your hands before it bites. |
| `RelocateAfterMiss` | true | If the bite doesn't kill, it flees and hides as a different item. |
| `RelocateMinDistance` | 15 | Its new hiding spot is at least this far (m) from every player, if possible. |
| `MoveSpeed` | 2.6 | Walking speed in player form. |
| `DetectionRadius` | 22 | How far away (m) it notices players to follow. |
| `FollowDistance` | 2 | Distance it keeps from the player it follows. |
| `TrustTime` | 8 | Seconds it plays teammate before it may attack its target. |
| `IsolationRadius` | 8 | It only attacks someone with no other player within this radius (m). |
| `AttackRange` | 2.2 | Distance from which it attacks. |
| `AttackCooldown` | 25 | Seconds between attacks. |
| `ChargeStamina` | 2 | Seconds it can sprint at a target before it's out of breath. |
| `StaminaRecovery` | 8 | Seconds to fully catch its breath. |
| `ChainTransform` | true | It takes the form of every new victim (otherwise it keeps its first). |
| `FleeAfterHits` | 2 | After this many hits it runs away and hides as an item again (0 = never). |
| `FleeSpeed` | 5.5 | Running speed while fleeing. |
| `BodyStrength` | 2.3 | Combined grab strength needed to carry it in player form (one player = 1.0, +0.2 per strength upgrade). |

### Voice
| Setting | Default | |
|---|---|---|
| `ShareMyVoice` | true | Let the mimic speak with your voice if it kills you (see above). |
| `VoiceVolume` | 1 | Volume of mimicked voices on your end. |
| `SpeakIntervalMin` / `SpeakIntervalMax` | 5 / 17 | Seconds between its lines. |
| `SpeakRadius` | 20 | It only talks when a player is within this distance (m). |
| `VoiceThreshold` | 0.015 | How loud counts as speech when your clips are recorded. |
| `PauseToEndClip` | 0.9 | Seconds of silence that end a clip. |
| `MaxStoredClips` | 16 | How many of your clips are kept. |

### Testing
For trying the mimic out. All are off by default.

| Setting | |
|---|---|
| `OnlyMimic` | No other monsters, and a mimic always spawns. |
| `StartSkinned` | The mimic starts out wearing a random player's form (yours, when solo). |
| `TransformWithoutKill` | When grabbed, it takes the holder's form without hurting them. |
| `Harmless` | It deals no damage. |
| `SpawnInStartRoom` | It hides next to the truck. |

## Feedback

Found a bug or have an idea? Open an issue on [GitHub](https://github.com/TheSoeren/repo-mimic/issues)
and attach your `BepInEx/LogOutput.log`. Lines from the mod start with `Mimic`.
