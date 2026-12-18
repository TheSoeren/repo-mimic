# Changelog

## 1.0.1

- **Fixed:** grabbing the mimic showed its name, "Mimic", in red like other monsters, giving the
  disguise away. It now shows nothing.

## 1.0.0

First release.

- **The mimic**, a new monster that hides as a real valuable. When someone picks it up, it thrashes
  in their hands, then leaps at their face and bites.
- **Taking a form:** a bite that kills lets it become its victim, with their avatar, cosmetics, name
  tag and running speed.
- **Voice:** in player form it speaks with lines its victim said over voice chat. The clips are
  kept in memory only and leave a player's computer only if a mimic kills them (`ShareMyVoice` to
  opt out).
- **Teammate act:** in player form it follows the group, listens for noises and attacks players who
  are alone. It flees and hides as loot again after taking hits.
- **Spawning:** at most one mimic per level, on top of the normal monsters (`SpawnChance`).
- **Settings:** behaviour, voice and testing options (`OnlyMimic`, `StartSkinned`,
  `TransformWithoutKill`, `Harmless`, `SpawnInStartRoom`). Changes apply while the game is running.
