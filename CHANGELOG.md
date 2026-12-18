# Changelog

## 1.1.2

- The log now shows the game's memory use at the start of every level, to track down crashes from
  running out of memory in long sessions.

## 1.1.1

- **Fixed:** if you died crouching, the mimic wearing your body was missing its lower half.

## 1.1.0

The disguised mimic can now be beaten, but you have to notice it in time.

- **Dodging the bite:** it aims at your head the moment it starts shaking in your hands (0.7 s) and
  can't steer. Duck or step away in time and it misses, even if you threw it away.
- **A landed bite knocks you down** (2.5 s) while the mimic runs off.
- **A dodged bite leaves it dazed** on the floor for 1.5 s: grab it and slam it.
- **Its own health:** 5 hard hits (slams, throws, weapons) kill it, whatever valuable it pretends
  to be. It no longer breaks or loses value like a normal valuable. Each hit makes it yelp and puff
  smoke. If it escapes and hides again, it is healed.
- **Running away:** it hovers along the floor with a waddling walk instead of hopping (the hops
  damaged it, and it couldn't climb stairs). You can grab it, but on your own it wriggles free
  after 1.75 s; two players can pin it down. When nobody is looking it spins, shrinks and vanishes
  in a puff of smoke.
- **New settings** in the "Item form" section: `ItemHealth`, `ItemHitForce`, `DazeTime`,
  `SlipFreeTime`, `ItemHoldStrength`, `HealOnEscape`, `BiteKnockdown`. `ShakeTime` now defaults
  to 0.7 s.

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
