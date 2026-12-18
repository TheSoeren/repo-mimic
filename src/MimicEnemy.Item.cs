using System.Collections;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using UnityEngine.AI;
using static Mimic.Spots;

namespace Mimic
{
    /// <summary>The item form: a genuine valuable that bites whoever picks it up.</summary>
    public partial class MimicEnemy
    {
        // ---- item form -------------------------------------------------------------------------

        private GameObject item;
        private PhysGrabObject itemGrab;
        private Rigidbody itemRb;
        private bool destroyingItem;
        private bool fleeing;
        private float itemCooldown;
        private string lastLook;

        // Its own health in item form: hard hits (slams, throws, weapons) instead of the valuable's breaking,
        // so it takes the same beating whatever it is disguised as.
        private int itemHits;
        private bool itemDying;
        private float hitImmuneUntil, hitCooldown;
        private Vector3 preStepVel, selfKick;

        private void SpawnItem(ItemSpot spot)
        {
            var vd = ValuableDirector.instance;
            var sized = spot.size == ValuableVolume.Type.Tiny ? vd.tinyValuables
                : spot.size == ValuableVolume.Type.Small ? vd.smallValuables
                : spot.size == ValuableVolume.Type.Medium ? vd.mediumValuables
                : null;
            var pool = (sized != null ? new[] { sized } : new[] { vd.smallValuables, vd.mediumValuables, vd.tinyValuables })
                .Where(l => l != null).SelectMany(l => l).Where(r => r != null && r.IsValid()).ToList();
            if (pool.Count == 0) pool = new[] { vd.smallValuables, vd.mediumValuables, vd.tinyValuables }
                .Where(l => l != null).SelectMany(l => l).Where(r => r != null && r.IsValid()).ToList();
            if (pool.Count == 0) pool = new[] { vd.bigValuables }.Where(l => l != null).SelectMany(l => l).ToList();
            if (pool.Count == 0) { Plugin.Log.LogWarning("Mimic: no valuable prefabs in this level."); return; }

            var fresh = pool.Where(r => r.PrefabName != lastLook).ToList();
            var pick = (fresh.Count > 0 ? fresh : pool)[Random.Range(0, (fresh.Count > 0 ? fresh : pool).Count)];
            lastLook = pick.PrefabName;

            var pos = spot.pos;
            var rot = spot.rot;
            var go = GameManager.Multiplayer()
                ? PhotonNetwork.InstantiateRoomObject(pick.ResourcePath, pos, rot, 0)
                : Instantiate(pick.Prefab, pos, rot);
            if (!go) { Plugin.Log.LogWarning($"Mimic: could not spawn {pick.ResourcePath}."); return; }

            item = go;
            itemGrab = go.GetComponent<PhysGrabObject>();
            itemRb = go.GetComponent<Rigidbody>();
            destroyingItem = false;
            fleeing = false;
            itemDying = false;
            if (Plugin.HealOnEscape.Value) itemHits = 0;
            itemCooldown = 4f;
            phase = Phase.Item;
            preStepVel = itemRb ? itemRb.linearVelocity : Vector3.zero;
            selfKick = Vector3.zero;
            hitImmuneUntil = Time.time + 1f; // settling in at its spot isn't a hit
            StartCoroutine(WatchHits(go));
            StartCoroutine(KeepOutOfHaulGoal(go.GetComponent<ValuableObject>()));
            Plugin.Log.LogInfo($"Mimic is hiding as {pick.PrefabName} at {pos} ({(spot.size?.ToString() ?? "floor")} spot).");
        }

        /// <summary>A valuable that spawns late adds itself to the level's max haul; take it back out.</summary>
        private static IEnumerator KeepOutOfHaulGoal(ValuableObject v)
        {
            float t = 0f;
            while (v && !v.dollarValueSet && t < 10f) { t += Time.deltaTime; yield return null; }
            yield return null;
            if (v && v.dollarValueSet && RoundDirector.instance)
                RoundDirector.instance.haulGoalMax = Mathf.Max(0, RoundDirector.instance.haulGoalMax - (int)v.dollarValueCurrent);
        }

        private void DestroyItem()
        {
            if (!item) return;
            destroyingItem = true;
            if (itemGrab) itemGrab.DestroyPhysGrabObject();
            else Destroy(item);
            item = null;
        }

        private Vector3 ItemCenter => itemRb ? itemRb.worldCenterOfMass : item.transform.position;

        private void ItemTick()
        {
            if (!item)
            {
                if (!destroyingItem) Died("its item form was destroyed");
                return;
            }
            // it never breaks like a valuable (or loses value); only its own hit count can kill it
            itemGrab?.OverrideIndestructible(0.2f);
            if (busy || fleeing || itemDying) return;

            itemCooldown -= Time.deltaTime;
            if (itemCooldown > 0f) return;

            // It only reacts to being picked up.
            var holder = itemGrab ? itemGrab.playerGrabbing.Where(g => g && g.playerAvatar && !g.playerAvatar.deadSet)
                .Select(g => g.playerAvatar).FirstOrDefault() : null;
            if (holder) StartCoroutine(ItemStrike(holder));
        }

        private IEnumerator ItemStrike(PlayerAvatar victim)
        {
            busy = true;

            // It locks on the moment it starts shaking: the bite goes where their head is now. A player who
            // notices in time (ducks, steps away, throws it) makes it miss, and it lies there dazed.
            var lockOn = victim.PlayerVisionTarget.VisionTransform.position;

            // Thrash in their hands first, harder and harder (a quick slam is still possible), then bite.
            float shake = Mathf.Max(0f, Plugin.ShakeTime.Value);
            float t = 0f, tick = 0f;
            while (t < shake && item)
            {
                t += Time.deltaTime;
                tick -= Time.deltaTime;
                if (tick <= 0f && itemRb)
                {
                    tick = 0.03f;
                    float rage = Mathf.Lerp(0.6f, 1f, shake > 0f ? t / shake : 1f);
                    itemGrab.impactDetector?.ImpactDisable(0.2f); // the thrashing shouldn't break it
                    // kick against its current motion, so it jerks back and forth instead of drifting
                    var kick = Random.insideUnitSphere * 3.5f - itemRb.linearVelocity * 0.5f;
                    Kick(kick * rage);
                    itemRb.AddTorque(Random.insideUnitSphere * 30f * rage, ForceMode.VelocityChange);
                }
                yield return null;
            }
            if (!item) { busy = false; yield break; }

            // 1. break free: make everyone holding it let go, and keep them from re-grabbing
            yield return BreakFree(0.8f, 1f); // no re-grab for about as long as the lunge takes
            if (!item) { busy = false; yield break; }

            // 2. leap at their face and bite if it connects
            bool hit = false;
            if (victim && itemRb)
            {
                itemGrab.impactDetector?.ImpactDisable(1.2f); // hitting them shouldn't break it
                hitImmuneUntil = Time.time + 0.8f;            // nor count as a hit on it
                // from wherever it is, even thrown away: further off it just flies faster (and a bit longer)
                float flight = Mathf.Max(0.3f, Vector3.Distance(lockOn, ItemCenter) / 20f);
                var v = (lockOn - ItemCenter) / flight;
                v.y += 0.5f * -Physics.gravity.y * flight;          // arc so it lands on target
                itemRb.linearVelocity = v;
                itemRb.AddTorque(Random.insideUnitSphere * 8f, ForceMode.VelocityChange);

                // it can't steer: only a head still near the locked spot gets bitten, and only during the flight
                float t2 = 0f;
                while (t2 < flight + 0.1f && item && victim && !victim.deadSet)
                {
                    t2 += Time.deltaTime;
                    if (ItemHeld) BreakGrabs(1.5f);
                    if (Vector3.Distance(ItemCenter, victim.PlayerVisionTarget.VisionTransform.position) < 0.65f)
                    {
                        hit = true;
                        break;
                    }
                    yield return null;
                }
            }

            bool noKill = Plugin.TransformWithoutKill.Value;
            int damage = hit && !Plugin.Harmless.Value && !noKill ? Plugin.DisguiseDamage.Value : 0;
            if (noKill) Plugin.Log.LogInfo($"TransformWithoutKill: the mimic takes {victim.playerName}'s form without biting.");
            else if (hit) Plugin.Log.LogInfo($"Mimic bit {victim.playerName} for {damage}.");
            else Plugin.Log.LogInfo("Mimic's bite missed.");
            if (hit && !noKill) Knockdown(victim);
            yield return Hurt(victim, damage);

            if (!item) { busy = false; yield break; } // destroyed mid-strike: ItemTick handles it

            if (victim && (victim.deadSet || noKill))
            {
                OnNav(item.transform.position, 3f, out var floor);
                DestroyItem();
                yield return null;
                Reveal(floor, victim);
            }
            else if (Plugin.RelocateAfterMiss.Value)
            {
                busy = false;
                // only a dodged bite leaves it dazed; one that landed leaves its victim on the floor instead
                StartCoroutine(Flee(hit ? 0f : Plugin.DazeTime.Value));
                yield break;
            }
            else itemCooldown = 5f;
            busy = false;
        }

        /// <summary>A bite that lands knocks its victim prone (the game's tumble, as enemies do it), so dodging pays.</summary>
        private void Knockdown(PlayerAvatar victim)
        {
            float time = Plugin.BiteKnockdown.Value;
            if (time <= 0f || !victim || victim.deadSet || !victim.tumble) return;
            Plugin.Log.LogInfo($"Mimic knocks {victim.playerName} down for {time:0.0} s.");
            victim.tumble.TumbleRequest(true, false);
            victim.tumble.TumbleOverrideTime(time);
            var away = victim.transform.position - (item ? ItemCenter : victim.transform.position);
            away.y = 0f;
            var dir = (away.sqrMagnitude > 0.01f ? away.normalized : -victim.transform.forward) + Vector3.up * 0.4f;
            StartCoroutine(PushOver(victim, dir.normalized));
        }

        /// <summary>The tumble takes a moment to start; push them over once it has.</summary>
        private static IEnumerator PushOver(PlayerAvatar victim, Vector3 dir)
        {
            float t = 0f;
            while (victim && victim.tumble && !victim.tumble.isTumbling && t < 0.5f) { t += Time.deltaTime; yield return null; }
            if (!victim || !victim.tumble || !victim.tumble.isTumbling) yield break;
            victim.tumble.TumbleForce(dir * 10f);
            victim.tumble.TumbleTorque(Vector3.Cross(Vector3.up, dir) * 10f); // tip over backwards
        }

        /// <summary>Force every player holding the item to drop it (the way the game's enemies do).</summary>
        private void BreakGrabs(float noRegrab)
        {
            if (!itemGrab) return;
            itemGrab.OverrideGrabDisable(noRegrab);
            // -1 = "drop whatever you hold": the release then skips the grab-revision check,
            // which otherwise silently rejects it when the host's copy is out of date.
            foreach (var g in itemGrab.playerGrabbing.ToList())
                if (g) g.OverrideGrabRelease(-1, noRegrab);
        }

        private bool ItemHeld => itemGrab && itemGrab.playerGrabbing.Any(g => g && g.playerAvatar);

        /// <summary>Keep releasing until nobody holds it (or give up after maxTime).</summary>
        private IEnumerator BreakFree(float noRegrab, float maxTime)
        {
            float t = 0f, retry = 0f;
            int tries = 0;
            while (item && ItemHeld && t < maxTime)
            {
                if ((retry -= Time.deltaTime) <= 0f) { retry = 0.1f; tries++; BreakGrabs(noRegrab); }
                t += Time.deltaTime;
                yield return null;
            }
            if (item && ItemHeld) Plugin.Log.LogWarning($"Mimic could not break free after {tries} release attempts.");
            else if (tries > 0) Plugin.Log.LogInfo($"Mimic broke free ({tries} release attempt(s)).");
        }

        /// <summary>
        /// Run for it: optionally dazed on the floor first (after a missed bite), then hover away along its path
        /// with a waddling walk. Players can grab it, but held by too little strength it wriggles free after a
        /// moment. Once nobody can see it, it vanishes and hides as something else, elsewhere.
        /// </summary>
        private IEnumerator Flee(float daze = 0f)
        {
            fleeing = true;
            var target = FindSpot(false, true);
            float t = 0f, unseen = 0f, look = 0f, steer = 0f, stepPhase = 0f, free = 10f, held = 0f, thrash = 0f, twitch = 0.3f;
            var dir = Vector3.forward;
            bool walking = false, wasDazed = daze > 0f;
            float halfHeight = 0.2f;
            var baseRot = Quaternion.identity;
            var cols = item.GetComponentsInChildren<Collider>().Where(c => c && !c.isTrigger).ToArray();
            if (wasDazed)
            {
                Plugin.Log.LogInfo($"Mimic is dazed for {daze:0.0} s.");
                if (itemGrab) itemGrab.grabDisableTimer = 0f; // the break-free's grab block ends: it's free to grab
            }

            // how far its center sits above its lowest point, and the yaw it keeps (the walk only tilts it
            // side to side); measured again whenever it starts walking, since a player may have turned it
            void Measure()
            {
                halfHeight = 0.2f;
                if (cols.Length > 0)
                {
                    var b = cols[0].bounds;
                    foreach (var c in cols) if (c) b.Encapsulate(c.bounds);
                    halfHeight = ItemCenter.y - b.min.y;
                }
                baseRot = Quaternion.Euler(0f, item.transform.eulerAngles.y, 0f);
            }

            const float speed = 3.6f, accel = 10f, hover = 0.15f, stride = 0.35f, bobHeight = 0.06f, waddle = 10f;
            while (item)
            {
                float dt = Time.deltaTime;
                if (itemDying) { yield return null; continue; }
                t += dt;
                look -= dt;
                steer -= dt;
                bool isHeld = ItemHeld;

                // ---- dazed: lies there (gravity, no hovering), twitching now and then; free to grab and hit
                if (daze > 0f)
                {
                    daze -= dt;
                    // landing from its own lunge isn't a hit
                    if (itemRb && itemRb.linearVelocity.magnitude > 2f && t < 1.5f) hitImmuneUntil = Mathf.Max(hitImmuneUntil, Time.time + 0.1f);
                    if ((twitch -= dt) <= 0f && itemRb && !isHeld)
                    {
                        twitch = Random.Range(0.35f, 0.8f);
                        itemRb.AddTorque(Random.insideUnitSphere * 3f, ForceMode.VelocityChange);
                    }
                    unseen = 0f;
                    if (daze <= 0f) { Plugin.Log.LogInfo("Mimic comes to and runs."); free = isHeld ? 0f : 10f; }
                    yield return null;
                    continue;
                }

                // ---- held: wriggle, and slip out unless held by enough combined strength
                if (isHeld)
                {
                    held += dt;
                    float strength = itemGrab.playerGrabbing.Where(g => g && g.playerAvatar).Sum(g => g.grabStrength);
                    bool overpowered = strength >= Plugin.ItemHoldStrength.Value - 0.01f;
                    if ((thrash -= dt) <= 0f && itemRb)
                    {
                        thrash = 0.08f;
                        float rage = overpowered ? 0.35f : 1f; // pinned down it can only squirm
                        itemGrab.impactDetector?.ImpactDisable(0.1f);
                        Kick((Random.insideUnitSphere * 1.2f - itemRb.linearVelocity * 0.2f) * rage);
                        itemRb.AddTorque(Random.insideUnitSphere * 12f * rage, ForceMode.VelocityChange);
                    }
                    if (!overpowered && held >= Plugin.SlipFreeTime.Value)
                    {
                        Plugin.Log.LogInfo($"Mimic slipped free (held with strength {strength:0.0}, needs {Plugin.ItemHoldStrength.Value:0.0}).");
                        BreakGrabs(0.75f);
                        held = 0f;
                    }
                }
                else held = 0f;

                // Players can grab it while it runs, and slam or throw it: while held, and until it has
                // landed after being let go, it doesn't move on its own.
                free = isHeld ? 0f : free + dt;
                if (walking && free <= 0f) walking = false;
                if (!walking && free >= 0.8f && itemRb && (itemRb.linearVelocity.magnitude < 1.5f || free >= 2.5f))
                {
                    walking = true;
                    Measure();
                }
                if (!walking) unseen = 0f; // it never vanishes from someone's hands or mid-throw

                if (itemRb && walking)
                {
                    itemGrab?.impactDetector?.ImpactDisable(0.25f); // no clatter from its own bumping along
                    if (steer <= 0f) { steer = 0.25f; dir = FleeDirection(target); }

                    var v = itemRb.linearVelocity;
                    var flat = Vector3.MoveTowards(new Vector3(v.x, 0f, v.z), dir * speed, accel * dt);

                    // a walk cycle: every stride is one step; sin goes + then - over two steps
                    stepPhase += flat.magnitude * dt / stride;
                    float s = Mathf.Sin(stepPhase * Mathf.PI);

                    var c = ItemCenter;
                    if (GroundBelow(c, out float groundY))
                    {
                        // float a little above the floor (and so up stairs), bobbing up on every step
                        itemGrab?.OverrideZeroGravity(0.2f);
                        float wantY = groundY + halfHeight + hover + Mathf.Abs(s) * bobHeight;
                        float vy = Mathf.Clamp((wantY - c.y) * 10f, -4f, 4f);
                        itemRb.linearVelocity = new Vector3(flat.x, vy, flat.z);
                    }
                    else itemRb.linearVelocity = new Vector3(flat.x, v.y, flat.z); // over a drop: let it fall

                    // waddle: lean to one side, then the other, on alternate steps
                    var want = Quaternion.AngleAxis(s * waddle, dir) * baseRot;
                    (want * Quaternion.Inverse(item.transform.rotation)).ToAngleAxis(out float angle, out var axis);
                    if (angle > 180f) angle -= 360f;
                    itemRb.angularVelocity = !float.IsNaN(axis.x) && !float.IsInfinity(axis.x)
                        ? Vector3.ClampMagnitude(axis * (angle * Mathf.Deg2Rad * 12f), 12f)
                        : Vector3.zero;
                }

                if (look <= 0f)
                {
                    look = 0.2f;
                    unseen = SeenByAnyone(ItemCenter) ? 0f : unseen + 0.2f;
                }

                if (unseen >= 1f && t >= 1f)
                {
                    var spot = FindItemSpot(false, true);
                    if (spot != null)
                    {
                        Plugin.Log.LogInfo("Mimic escaped and is hiding as something else.");
                        yield return Vanish();
                        if (!item) { fleeing = false; yield break; } // destroyed while vanishing: ItemTick handles it
                        DestroyItem();
                        yield return null;
                        SpawnItem(spot.Value);
                        yield break;
                    }
                    t = 0f;
                }
                yield return null;
            }
            fleeing = false;
        }

        // ---- its own health in item form ---------------------------------------------------------

        /// <summary>A push of its own (thrashing): left out when telling hits from its own moves.</summary>
        private void Kick(Vector3 velocityChange)
        {
            if (!itemRb) return;
            itemRb.AddForce(velocityChange, ForceMode.VelocityChange);
            selfKick += velocityChange;
        }

        private void FixedUpdate()
        {
            if (Host && phase == Phase.Item && itemRb) preStepVel = itemRb.linearVelocity;
        }

        /// <summary>
        /// Host: after every physics step, a sudden change of velocity it didn't cause itself is a hit
        /// (a slam into a wall or the floor, a hard throw landing, a weapon). Its own hovering and lunging
        /// set the velocity outside the physics step, so they never count.
        /// </summary>
        private IEnumerator WatchHits(GameObject go)
        {
            var wait = new WaitForFixedUpdate();
            while (item == go && phase == Phase.Item && !itemDying)
            {
                yield return wait;
                if (item != go || !itemRb) yield break;
                float dv = (itemRb.linearVelocity - preStepVel - selfKick).magnitude;
                selfKick = Vector3.zero;
                hitCooldown -= Time.fixedDeltaTime;
                if (dv >= Plugin.ItemHitForce.Value && hitCooldown <= 0f && Time.time >= hitImmuneUntil)
                {
                    hitCooldown = 0.5f; // one slam (and its bounces) is one hit
                    ItemHit(dv);
                }
            }
        }

        private void ItemHit(float dv)
        {
            if (itemDying || !item) return;
            itemHits++;
            int max = Mathf.Max(1, Plugin.ItemHealth.Value);
            Plugin.Log.LogInfo($"Mimic (item) took a hit ({dv:0.0} m/s): {itemHits}/{max}.");
            SendItemFx(itemHits, max);

            if (itemHits >= max)
            {
                // smashed: break it the way the game breaks a valuable (pieces, smoke, sound)
                Plugin.Log.LogInfo("Mimic was smashed in item form.");
                itemDying = true;
                BreakGrabs(3f);
                if (itemGrab && itemGrab.impactDetector) itemGrab.impactDetector.DestroyObject(true, true);
                else DestroyItem();
                return;
            }

            if (itemRb) itemRb.AddTorque(Random.insideUnitSphere * 15f, ForceMode.VelocityChange); // shudder
            // found out while still playing dead: run
            if (!busy && !fleeing && !ItemHeld) StartCoroutine(Flee());
        }

        private void SendItemFx(int hits, int max)
        {
            var pv = item.GetComponent<PhotonView>();
            if (SemiFunc.IsMultiplayer() && pv) view.RPC(nameof(ItemHitRPC), RpcTarget.All, pv.ViewID, hits, max);
            else PlayItemHitFx(item, hits, max);
        }

        [PunRPC]
        private void ItemHitRPC(int itemView, int hits, int max, PhotonMessageInfo info = default)
        {
            if (!SemiFunc.MasterOnlyRPC(info)) return;
            var v = PhotonView.Find(itemView);
            if (v) PlayItemHitFx(v.gameObject, hits, max);
        }

        /// <summary>Every client: a pitched-up crack of the valuable's own break sound and a puff of its smoke.</summary>
        private void PlayItemHitFx(GameObject go, int hits, int max)
        {
            if (!go || hits >= max) return; // the kill uses the game's own break effects
            var detector = go.GetComponent<PhysGrabObjectImpactDetector>();
            var rb = go.GetComponent<Rigidbody>();
            var center = rb ? rb.worldCenterOfMass : go.transform.position;
            if (detector)
            {
                var sound = detector.impactAudio ? detector.impactAudio.breakMedium : null;
                var src = sound?.Play(center);
                if (src) src.pitch *= 1.35f; // higher, like a yelp
                if (detector.particles) detector.particles.ImpactSmoke(12, center, 1f);
            }
        }

        private const float VanishTime = 0.5f;

        /// <summary>Host: hold the item still and spin it while every client shrinks it and puffs it away.</summary>
        private IEnumerator Vanish()
        {
            var view = item.GetComponent<PhotonView>();
            if (SemiFunc.IsMultiplayer() && view) this.view.RPC(nameof(VanishRPC), RpcTarget.All, view.ViewID);
            else StartCoroutine(VanishFx(item));

            float t = 0f;
            while (item && t < VanishTime + 0.1f)
            {
                t += Time.deltaTime;
                if (ItemHeld) BreakGrabs(1f);
                itemGrab?.OverrideGrabDisable(0.5f);
                itemGrab?.OverrideZeroGravity(0.2f);
                itemGrab?.impactDetector?.ImpactDisable(0.25f);
                if (itemRb)
                {
                    itemRb.linearVelocity = Vector3.zero;
                    itemRb.angularVelocity = Vector3.up * Mathf.Lerp(2f, 20f, t / VanishTime); // spins up as it shrinks
                }
                yield return null;
            }
        }

        [PunRPC]
        private void VanishRPC(int itemView, PhotonMessageInfo info = default)
        {
            if (!SemiFunc.MasterOnlyRPC(info)) return;
            var v = PhotonView.Find(itemView);
            if (v) StartCoroutine(VanishFx(v.gameObject));
        }

        /// <summary>Every client: shrink the item to nothing, then a puff of the game's own valuable smoke where it was.</summary>
        private static IEnumerator VanishFx(GameObject go)
        {
            var start = go.transform.localScale;
            var detector = go.GetComponent<PhysGrabObjectImpactDetector>();
            var rb = go.GetComponent<Rigidbody>();
            float t = 0f;
            while (go && t < VanishTime)
            {
                t += Time.deltaTime;
                float k = t / VanishTime;
                go.transform.localScale = start * Mathf.Max(0.02f, 1f - k * k); // slow at first, then gone
                yield return null;
            }
            if (!go) yield break;

            var center = rb ? rb.worldCenterOfMass : go.transform.position;
            var particles = detector ? detector.particles : null;
            if (particles)
            {
                // detach first, so the puff outlives the item and isn't shrunk with it
                particles.transform.SetParent(null, true);
                particles.transform.localScale = Vector3.one;
                particles.ImpactSmoke(25, center, start.magnitude);
                Object.Destroy(particles.gameObject, 4f);
            }
        }

        /// <summary>The floor under the item (ignoring the item itself), within a short reach.</summary>
        private bool GroundBelow(Vector3 from, out float groundY)
        {
            groundY = 0f;
            float best = float.MaxValue;
            foreach (var h in Physics.RaycastAll(from, Vector3.down, 2.5f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!h.collider || h.collider.transform.IsChildOf(item.transform)) continue;
                if (h.collider.attachedRigidbody && !h.collider.attachedRigidbody.isKinematic) continue; // not other loose props
                if (h.distance < best) { best = h.distance; groundY = h.point.y; }
            }
            return best < float.MaxValue;
        }

        private Vector3 FleeDirection(Vector3? target)
        {
            var from = item.transform.position;
            if (target != null && OnNav(from, 2f, out var start))
            {
                var path = new NavMeshPath();
                if (NavMesh.CalculatePath(start, target.Value, Filter(), path) && path.corners.Length > 1)
                {
                    var d = path.corners[1] - from;
                    d.y = 0f;
                    if (d.sqrMagnitude > 0.01f) return d.normalized;
                }
            }
            var nearest = Living().OrderBy(p => Vector3.Distance(p.transform.position, from)).FirstOrDefault();
            var away = nearest ? from - nearest.transform.position : Random.insideUnitSphere;
            away.y = 0f;
            return away.sqrMagnitude > 0.01f ? away.normalized : Vector3.forward;
        }
    }
}
