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
            itemCooldown = 4f;
            phase = Phase.Item;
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
            if (busy || fleeing) return;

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
                    itemRb.AddForce(kick * rage, ForceMode.VelocityChange);
                    itemRb.AddTorque(Random.insideUnitSphere * 30f * rage, ForceMode.VelocityChange);
                }
                yield return null;
            }
            if (!item) { busy = false; yield break; }

            // 1. break free: make everyone holding it let go, and keep them from re-grabbing
            yield return BreakFree(1.5f, 1f);
            if (!item) { busy = false; yield break; }

            // 2. leap at their face and bite if it connects
            bool hit = false;
            if (victim && itemRb)
            {
                itemGrab.impactDetector?.ImpactDisable(1.2f); // hitting them shouldn't break it
                var head = victim.PlayerVisionTarget.VisionTransform.position;
                const float flight = 0.3f;
                var v = (head - ItemCenter) / flight;
                v.y += 0.5f * -Physics.gravity.y * flight;          // arc so it lands on target
                itemRb.linearVelocity = Vector3.ClampMagnitude(v, 14f);
                itemRb.AddTorque(Random.insideUnitSphere * 8f, ForceMode.VelocityChange);

                float t2 = 0f;
                while (t2 < 0.7f && item && victim && !victim.deadSet)
                {
                    t2 += Time.deltaTime;
                    if (ItemHeld) BreakGrabs(1.5f);
                    var c = ItemCenter;
                    if (Vector3.Distance(c, victim.PlayerVisionTarget.VisionTransform.position) < 1.1f
                        || Vector3.Distance(c, victim.transform.position + Vector3.up * 0.8f) < 1.0f)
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
                StartCoroutine(Flee());
                yield break;
            }
            else itemCooldown = 5f;
            busy = false;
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

        /// <summary>Hop away; once nobody can see it, vanish and hide as something else, elsewhere.</summary>
        private IEnumerator Flee()
        {
            fleeing = true;
            var target = FindSpot(false, true);
            float t = 0f, unseen = 0f, hop = 0.1f, look = 0f;
            BreakGrabs(1.5f);

            while (item)
            {
                float dt = Time.deltaTime;
                if (ItemHeld) BreakGrabs(1f); // slippery while running
                t += dt;
                hop -= dt;
                look -= dt;

                if (hop <= 0f && itemRb && Mathf.Abs(itemRb.linearVelocity.y) < 1.5f)
                {
                    hop = Random.Range(0.45f, 0.7f);
                    var dir = FleeDirection(target);
                    if (itemGrab) itemGrab.impactDetector?.ImpactDisable(0.9f); // don't let its own hops break it
                    itemRb.AddForce(dir * 3.4f + Vector3.up * 3.2f, ForceMode.VelocityChange);
                    itemRb.AddTorque(Random.insideUnitSphere * 4f, ForceMode.VelocityChange);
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
