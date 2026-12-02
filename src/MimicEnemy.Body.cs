using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using UnityEngine;
using UnityEngine.AI;
using static Mimic.Spots;

namespace Mimic
{
    /// <summary>The player form: walks with the group as their teammate, until someone is alone.</summary>
    public partial class MimicEnemy
    {
        // ---- player form (enemy body) ------------------------------------------------------------

        private GrabForce grabImpossible, grabFree;
        private Vector3 bodyHome;    // where the body stands; it respawns there
        private PlayerAvatar target;
        private bool charging, exhausted, strikeRunning;
        private float chargeSpeed = 5f;
        private float stamina = 999f;
        private float attackCooldown, speakTimer, repathTimer, isolatedTimer, keepAliveTimer;
        private int lastHealth, hitsTaken;
        private bool bodyFleeing;
        private bool bodyAwake;   // spawn-time health changes aren't hits

        /// <summary>Become the player form: put the enemy where the item was and spawn it in the victim's looks.</summary>
        private void Reveal(Vector3 floor, PlayerAvatar form)
        {
            bodyMax = MaxHealthOf(form);
            if (enemyHealth) enemyHealth.health = bodyMax; // impact damage, orb drop etc. are set in the prefab
            formViewID = form.photonView.ViewID;
            chargeSpeed = SprintSpeedOf(form);
            Plugin.Log.LogInfo($"Mimic form: {form.playerName}, {bodyMax} max health, runs at {chargeSpeed:0.0} like them.");
            Send(nameof(SetFormRPC), RpcTarget.AllBuffered, formViewID);

            phase = Phase.Body;
            attackCooldown = Plugin.AttackCooldown.Value;
            speakTimer = Random.Range(3f, 6f);
            lastHealth = -1;
            hitsTaken = 0;
            bodyAwake = false;
            bodyFleeing = false;
            target = null;
            mode = Mode.Roam;
            noticing = null;
            StartCoroutine(WakeBody(floor));
        }

        private IEnumerator WakeBody(Vector3 floor)
        {
            bodyHome = floor;
            // Move the (inactive) body first so it doesn't appear where it last was, then skip the respawn timer.
            enemy.transform.position = floor;
            if (enemy.Rigidbody) enemy.Rigidbody.transform.position = floor + (enemy.Rigidbody.followTarget.position - enemy.transform.position);
            float t = 0f;
            while (!enemyParent.Spawned && t < 10f)
            {
                enemyParent.DespawnedTimer = Mathf.Min(enemyParent.DespawnedTimer, 0.05f);
                t += Time.deltaTime;
                yield return null;
            }
            yield return null;
            // the copied player's max health; damage carries over between forms as a share of it
            if (enemyHealth) enemyHealth.healthCurrent = Mathf.Max(1, Mathf.RoundToInt(healthShare * bodyMax));
            lastHealth = -1; // the reset above is not a hit
            bodyAwake = true;
            if (enemyParent.Spawned)
            {
                enemy.EnemyTeleported(bodyHome);
                enemy.CurrentState = EnemyState.Roaming;
                Plugin.Log.LogInfo($"Mimic body awake at {bodyHome}.");
            }
            else Plugin.Log.LogWarning("Mimic body did not spawn.");
        }

        private void BodyTick()
        {
            if (enemyHealth && (enemyHealth.dead || (enemyParent.Spawned && enemyHealth.healthCurrent <= 0)))
            {
                Died("its body ran out of health");
                return;
            }

            // Stay spawned: the game would otherwise despawn it on a timer.
            keepAliveTimer -= Time.deltaTime;
            if (keepAliveTimer <= 0f)
            {
                keepAliveTimer = 1f;
                enemyParent.SpawnedTimerPause(600f);
                if (!enemyParent.Spawned) enemyParent.DespawnedTimer = Mathf.Min(enemyParent.DespawnedTimer, 0.5f);
            }
            if (!enemyParent.Spawned || !enemy.Rigidbody) return;
            if (enemy.TeleportedTimer <= 0f) bodyHome = enemy.transform.position; // respawn where it was
            if (enemy.CurrentState == EnemyState.Despawn) enemy.CurrentState = EnemyState.Roaming;

            // Overpowering: only enough combined grab strength can hold it (base player = 1.0).
            var grab = enemy.Rigidbody.physGrabObject;
            float strength = grab ? grab.playerGrabbing.Where(g => g).Sum(g => g.grabStrength) : 0f;
            enemy.Rigidbody.grabForceNeeded = strength >= Plugin.BodyStrength.Value - 0.01f ? grabFree : grabImpossible;

            // Found out: count hits, and run once it has taken enough.
            if (enemyHealth && bodyAwake)
            {
                int hp = enemyHealth.healthCurrent;
                if (lastHealth >= 0 && hp < lastHealth)
                {
                    hitsTaken++;
                    Plugin.Log.LogInfo($"Mimic body hit ({hp} HP left, hit {hitsTaken}).");
                }
                lastHealth = hp;
                int need = Plugin.FleeAfterHits.Value;
                if (need > 0 && hitsTaken >= need && !bodyFleeing && !busy) StartCoroutine(BodyFlee());
            }
            if (bodyFleeing) return;

            if (busy && strikeRunning && !enemy.IsStunned() && !enemy.Rigidbody.grabbed) return; // BodyStrike drives it
            if (busy || enemy.IsStunned() || enemy.Rigidbody.grabbed)
            {
                if (enemy.NavMeshAgent) enemy.NavMeshAgent.Stop(0.2f);
                return;
            }
            Stalk(Time.deltaTime);
        }

        private Vector3 BodyPos => enemy.Rigidbody ? enemy.Rigidbody.transform.position : enemy.transform.position;
        private float Dist(PlayerAvatar p) => Vector3.Distance(p.transform.position, BodyPos);

        // ---- can it actually walk to its target? -------------------------------------------------

        private bool targetReachable = true;
        private Vector3 reachPoint;
        private float reachTimer;
        private PlayerAvatar reachFor;
        private NavMeshPath reachPathCache;  // created on first use: Unity forbids it in a component's field initializer
        private NavMeshPath reachPath => reachPathCache ?? (reachPathCache = new NavMeshPath());

        /// <summary>Twice a second: is there a walkable path to the target, and where does it end?</summary>
        private void UpdateReach(float dt)
        {
            if (!target) { targetReachable = true; reachFor = null; return; }
            if (target == reachFor && (reachTimer -= dt) > 0f) return;
            reachTimer = 0.5f;
            reachFor = target;

            var feet = target.transform.position;
            bool was = targetReachable;
            targetReachable = false;
            reachPoint = BodyPos;
            if (OnNav(BodyPos, 2f, out var from))
            {
                bool onNav = NavMesh.SamplePosition(feet, out var hit, 1.2f, Filter());
                var to = onNav ? hit.position : feet;
                if (NavMesh.CalculatePath(from, to, Filter(), reachPath) && reachPath.corners.Length > 0)
                {
                    var end = reachPath.corners[reachPath.corners.Length - 1];
                    reachPoint = end;
                    var off = feet - end;
                    float up = Mathf.Abs(off.y);
                    off.y = 0f;
                    targetReachable = onNav && reachPath.status == NavMeshPathStatus.PathComplete && off.magnitude < 1.2f && up < 1.3f;
                }
            }
            if (was && !targetReachable) Plugin.Log.LogInfo($"Mimic can't reach {target.playerName} and waits below.");
            if (!targetReachable && charging) { charging = false; repathTimer = 0f; }
        }

        /// <summary>Distance on the floor: the body floats above its feet, the player's position is at theirs.</summary>
        private float FlatDist(PlayerAvatar p)
        {
            var d = p.transform.position - BodyPos;
            d.y = 0f;
            return d.magnitude;
        }

        private void Stalk(float dt)
        {
            var living = Living();
            var agent = enemy.NavMeshAgent;
            if (!agent) return;
            attackCooldown -= dt;
            repathTimer -= dt;
            speakTimer -= dt;
            Sense(living, dt);

            // The moment it can kill (target alone, in sight, cooldown over) it drops the act and runs at them.
            bool alone = target && living.All(o => o == target || Vector3.Distance(o.transform.position, target.transform.position) > Plugin.IsolationRadius.Value);
            UpdateReach(dt);

            // Plays teammate first: only once it has followed its target (in sight) long enough may it attack.
            if (target && inSight) followTime += dt;
            bool trusted = followTime >= Mathf.Max(0f, Plugin.TrustTime.Value);
            bool chance = target && attackCooldown <= 0f && alone && inSight && targetReachable && trusted;

            // Stamina: it can only sprint so long, then has to walk until it got its breath back.
            float maxStamina = Mathf.Max(0.5f, Plugin.ChargeStamina.Value);
            stamina = Mathf.Min(stamina, maxStamina);
            if (charging) stamina -= dt;
            else stamina = Mathf.Min(maxStamina, stamina + dt * maxStamina / Mathf.Max(0.5f, Plugin.StaminaRecovery.Value));
            if (stamina <= 0f && !exhausted) { exhausted = true; Plugin.Log.LogInfo("Mimic is out of breath."); }
            if (exhausted && stamina >= maxStamina * 0.6f) exhausted = false;

            bool charge = chance && !exhausted;
            if (charge && !charging) { Plugin.Log.LogInfo($"Mimic sees its chance and runs at {target.playerName}."); repathTimer = 0f; }
            charging = charge;
            agent.OverrideAgent(charging ? chargeSpeed : Plugin.MoveSpeed.Value, charging ? 30f : 12f, 0.2f);
            if (charging) enemy.Rigidbody.OverrideFollowPosition(0.2f, enemy.Rigidbody.positionSpeedChase * 2f); // keep the body on the agent at speed

            if (repathTimer <= 0f)
            {
                repathTimer = charging ? 0.1f : 0.3f;
                if (target)
                {
                    // Act like a teammate: tag along at a distance; charge when it gets its chance.
                    // Lost from sight: head to where they were last seen.
                    var goal = lostSight > 0.5f ? lastSeenPos : target.transform.position;
                    float keep = lostSight > 0.5f ? 0.5f : charging ? 0f : Plugin.FollowDistance.Value;
                    // Up on something it can't walk to: wait at the closest spot below, like a teammate would.
                    if (!targetReachable && lostSight <= 0.5f) { goal = reachPoint; keep = 0f; }
                    var to = goal - enemy.transform.position;
                    to.y = 0f;
                    // hysteresis: start walking only once clearly too far, so it doesn't stop-and-go
                    if (charging) agent.SetDestination(goal);
                    else if (!targetReachable && lostSight <= 0.5f)
                    {
                        if (to.magnitude > 0.8f) agent.SetDestination(goal);
                        else agent.ResetPath();
                    }
                    else if (to.magnitude > keep + (agent.HasPath() ? 0f : 0.8f)) agent.SetDestination(goal - to.normalized * keep);
                    else agent.ResetPath();
                }
                else if (mode == Mode.Investigate) SearchStep(agent, 0.3f);
                else if (!agent.HasPath())
                {
                    var points = LevelGenerator.Instance ? LevelGenerator.Instance.LevelPathPoints : null;
                    if (points != null && points.Count > 0)
                    {
                        var p = points[Random.Range(0, points.Count)];
                        if (p) agent.SetDestination(p.transform.position);
                    }
                }
            }
            if (mode == Mode.Investigate) investigateTime += dt;

            var vel = agent.AgentVelocity;
            vel.y = 0f;
            Vector3 lookAt = vel.sqrMagnitude > 0.05f ? BodyPos + vel
                : target ? target.transform.position
                : noticing ? noticing.transform.position
                : mode == Mode.Investigate ? BodyPos + glanceDir
                : BodyPos + enemy.Rigidbody.followTarget.forward;
            // calm head turns while searching, quick ones otherwise
            Face(lookAt, mode == Mode.Investigate && !target && !noticing && vel.sqrMagnitude <= 0.05f ? 140f : 360f);

            if (speakTimer <= 0f)
            {
                speakTimer = Random.Range(Plugin.SpeakIntervalMin.Value, Mathf.Max(Plugin.SpeakIntervalMin.Value, Plugin.SpeakIntervalMax.Value));
                if (living.Any(p => Dist(p) <= Plugin.SpeakRadius.Value))
                    Send(nameof(SpeakRPC), RpcTarget.All, Random.Range(0, int.MaxValue));
            }

            // Only strikes at someone it can actually see right now (not hidden under/behind things).
            // Charging: runs right into them and strikes on contact, without stopping.
            float range = charging ? ChargeStrikeRange : Plugin.AttackRange.Value;
            if (target && attackCooldown <= 0f && trusted && FlatDist(target) <= range && targetReachable && alone && inSight && CanSee(target))
            {
                isolatedTimer += dt;
                if (charging || isolatedTimer >= 0.8f)
                {
                    isolatedTimer = 0f;
                    StartCoroutine(BodyStrike(target, charging));
                    charging = false;
                }
            }
            else isolatedTimer = 0f;
        }

        // ---- senses: it only follows players it has actually seen --------------------------------

        private enum Mode { Roam, Investigate, Follow }
        private Mode mode;
        private Vector3 investigatePos, glanceDir = Vector3.forward, lastSeenPos;
        private float investigateTime, senseTimer, lostSight, followTime;
        private bool inSight;   // result of the last look at the target
        private readonly List<Vector3> searchPoints = new List<Vector3>();
        private int searchIndex;
        private float pointTime, pauseTime, glanceTimer;
        private bool pausing;

        private const float SearchRadius = 4f;     // checks spots this far around a noise / last sighting
        private const int SearchSpots = 4;
        private const float PausePerSpot = 1.4f;   // looks around this long at each spot
        private const float MaxSearchTime = 20f;
        private PlayerAvatar noticing;
        private float noticeTime;

        private const float NoticeDelay = 0.6f;   // must see someone this long before it follows
        private const float CloseRange = 2.5f;    // notices anyone this close, even behind it
        private const float FieldOfView = 130f;
        private const float GiveUpSearch = 8f;    // seconds out of sight before it stops following

        private Vector3 Eye => enemy.Vision && enemy.Vision.VisionTransform ? enemy.Vision.VisionTransform.position : BodyPos + Vector3.up * 1.3f;

        private bool CanSee(PlayerAvatar p)
        {
            if (!p) return false;
            float range = Plugin.DetectionRadius.Value * (p.isCrouching || p.isCrawling ? 0.5f : 1f);
            var to = p.PlayerVisionTarget.VisionTransform.position - Eye;
            if (to.magnitude > range) return false;
            var flat = new Vector3(to.x, 0f, to.z);
            var fwd = enemy.Rigidbody.followTarget ? enemy.Rigidbody.followTarget.forward : enemy.transform.forward;
            if (to.magnitude > CloseRange && Vector3.Angle(fwd, flat) > FieldOfView * 0.5f) return false;
            return SemiFunc.PlayerVisionCheck(Eye, range, p, false);
        }

        private void Sense(List<PlayerAvatar> living, float dt)
        {
            if (target && (target.deadSet || target.isDisabled)) { target = null; mode = Mode.Roam; }
            if ((senseTimer -= dt) > 0f) return; // looks 5x a second; inSight/lostSight hold until then
            float step = 0.2f - senseTimer;
            senseTimer = 0.2f;

            if (target)
            {
                inSight = CanSee(target);
                if (inSight) { lostSight = 0f; lastSeenPos = target.transform.position; }
                else if ((lostSight += step) >= GiveUpSearch)
                {
                    Plugin.Log.LogInfo($"Mimic lost track of {target.playerName}.");
                    target = null;
                    Investigate(lastSeenPos);
                }
                return;
            }

            var seen = living.Where(CanSee).OrderBy(Dist).FirstOrDefault();
            if (!seen) { noticing = null; noticeTime = 0f; return; }
            if (seen != noticing) { noticing = seen; noticeTime = 0f; }
            noticeTime += step;
            Face(seen.transform.position);
            if (noticeTime < NoticeDelay && Dist(seen) > CloseRange) return;

            Plugin.Log.LogInfo($"Mimic spotted {seen.playerName} and follows them.");
            target = seen;
            followTime = 0f;
            mode = Mode.Follow;
            lostSight = 0f;
            inSight = true;
            lastSeenPos = seen.transform.position;
            noticing = null;
            repathTimer = 0f;
        }

        /// <summary>Go and search the area around pos: the spot itself, then a few reachable spots nearby.</summary>
        private void Investigate(Vector3 pos)
        {
            mode = Mode.Investigate;
            investigatePos = OnNav(pos, 3f, out var nav) ? nav : pos;
            investigateTime = 0f;
            searchPoints.Clear();
            searchPoints.Add(investigatePos);

            var path = new NavMeshPath();
            for (int i = 0; i < 20 && searchPoints.Count < SearchSpots; i++)
            {
                var c = Random.insideUnitCircle * SearchRadius;
                if (!OnNav(investigatePos + new Vector3(c.x, 0f, c.y), 1.5f, out var spot)) continue;
                if (searchPoints.Any(q => Vector3.Distance(q, spot) < 1.5f)) continue;
                if (!NavMesh.CalculatePath(investigatePos, spot, Filter(), path) || path.status != NavMeshPathStatus.PathComplete) continue;
                searchPoints.Add(spot);
            }
            searchIndex = 0;
            BeginMove();
            var d = pos - BodyPos; d.y = 0f;
            glanceDir = d.sqrMagnitude > 0.01f ? d.normalized : Vector3.forward;
            repathTimer = 0f;
        }

        private void BeginMove()
        {
            pausing = false;
            pointTime = 0f;
            pauseTime = 0f;
        }

        private void SearchStep(EnemyNavMeshAgent agent, float step)
        {
            investigateTime += step;
            if (searchIndex >= searchPoints.Count || investigateTime >= MaxSearchTime) { mode = Mode.Roam; return; }
            var spot = searchPoints[searchIndex];

            if (!pausing)
            {
                pointTime += step;
                var vel = agent.AgentVelocity; vel.y = 0f;
                bool arrived = Vector3.Distance(BodyPos, spot) < 1.5f;
                bool stuck = pointTime > 1f && vel.sqrMagnitude < 0.05f && Vector3.Distance(BodyPos, spot) < 3.5f;
                if (arrived || stuck || pointTime > 6f)
                {
                    pausing = true;
                    agent.ResetPath();
                    glanceTimer = 0f;
                }
                else agent.SetDestination(spot);
                return;
            }

            // stand and look around a little: a couple of slow glances
            pauseTime += step;
            if ((glanceTimer -= step) <= 0f)
            {
                glanceTimer = Random.Range(0.6f, 0.9f);
                var away = spot - investigatePos; away.y = 0f;
                var basis = away.sqrMagnitude > 0.25f ? away.normalized : glanceDir;
                glanceDir = Quaternion.Euler(0f, Random.Range(-75f, 75f), 0f) * basis;
            }
            if (pauseTime >= PausePerSpot)
            {
                searchIndex++;
                BeginMove();
            }
        }

        /// <summary>A noise the game's enemies would react to (footsteps, voices, crashes), within earshot.</summary>
        private void Hear(Vector3 pos)
        {
            if (phase != Phase.Body || bodyFleeing || target || !enemyParent.Spawned) return;
            // already searching around there: keep going instead of starting over
            if (mode == Mode.Investigate && Vector3.Distance(pos, investigatePos) <= SearchRadius) return;
            Plugin.Log.LogInfo("Mimic heard something and goes to look.");
            Investigate(pos);
        }

        /// <summary>Exposed: run off, and once nobody sees it, shed the body and hide as an item again.</summary>
        private IEnumerator BodyFlee()
        {
            bodyFleeing = true;
            target = null;
            Plugin.Log.LogInfo("Mimic was found out and runs.");
            var dest = FindSpot(false, true);
            float t = 0f, unseen = 0f, look = 0f, repath = 0f;

            while (phase == Phase.Body)
            {
                float dt = Time.deltaTime;
                t += dt; look -= dt; repath -= dt;
                var agent = enemy.NavMeshAgent;
                if (agent && enemyParent.Spawned && !enemy.IsStunned() && !enemy.Rigidbody.grabbed)
                {
                    agent.OverrideAgent(Plugin.FleeSpeed.Value, 20f, 0.2f);
                    if (repath <= 0f)
                    {
                        repath = 0.5f;
                        if (dest == null || Vector3.Distance(BodyPos, dest.Value) < 2f) dest = FindSpot(false, true);
                        if (dest != null) agent.SetDestination(dest.Value);
                    }
                    var vel = agent.AgentVelocity;
                    vel.y = 0f;
                    if (vel.sqrMagnitude > 0.05f) Face(BodyPos + vel);
                }

                if (look <= 0f)
                {
                    look = 0.2f;
                    unseen = SeenByAnyone(BodyPos + Vector3.up * 1f) ? 0f : unseen + 0.2f;
                }

                if (unseen >= 1f && t >= 1f)
                {
                    var spot = FindItemSpot(false, true);
                    if (spot != null)
                    {
                        Plugin.Log.LogInfo("Mimic shed its disguise and is hiding as an item again.");
                        Hide();
                        yield return null;
                        SpawnItem(spot.Value);
                        yield break;
                    }
                    t = 0f;
                }
                yield return null;
            }
            bodyFleeing = false;
        }

        private int formViewID;

        private float healthShare = 1f;  // player-form health left, as a share of the form's max health
        private int bodyMax = 100;

        private static int MaxHealthOf(PlayerAvatar p) => p && p.playerHealth ? Mathf.Max(1, p.playerHealth.maxHealth) : 100;

        /// <summary>Sprint speed of that player, upgrades included (all players share the same base).</summary>
        private static float SprintSpeedOf(PlayerAvatar p)
        {
            var pc = PlayerController.instance;
            float baseSprint = pc ? pc.playerOriginalSprintSpeed - pc.SprintSpeedUpgrades : 0f;
            if (baseSprint <= 0.5f) baseSprint = 5f;
            int upgrades = 0;
            if (p && StatsManager.instance && p.steamID != null) StatsManager.instance.playerUpgradeSpeed.TryGetValue(p.steamID, out upgrades);
            return baseSprint + upgrades;
        }

        /// <summary>Despawn the body without it counting as a kill (it keeps its share of health for later).</summary>
        private void Hide()
        {
            if (enemyHealth && enemyHealth.healthCurrent > 0) healthShare = Mathf.Clamp01(enemyHealth.healthCurrent / (float)bodyMax);
            phase = Phase.Waiting; // SpawnItem makes it Item
            if (enemyParent.Spawned) enemyParent.Despawn();
            bodyFleeing = false;
        }

        private void Face(Vector3 point) => Face(point, 360f);

        private void Face(Vector3 point, float degreesPerSecond)
        {
            var ft = enemy.Rigidbody.followTarget;
            if (!ft) return;
            var dir = point - BodyPos;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) return;
            ft.rotation = Quaternion.RotateTowards(ft.rotation, Quaternion.LookRotation(dir), degreesPerSecond * Time.deltaTime);
        }

        private const float ChargeStrikeRange = 1.6f; // on the floor, bodies can't overlap much closer

        /// <param name="running">strike out of a charge: keep running into them instead of stopping</param>
        private IEnumerator BodyStrike(PlayerAvatar victim, bool running)
        {
            busy = true;
            strikeRunning = running;
            Face(victim.transform.position);
            Send(nameof(LungeRPC), RpcTarget.All);

            float windup = running ? 0.12f : 0.45f;
            for (float t = 0f; t < windup && victim; t += Time.deltaTime)
            {
                if (running && enemy && enemy.NavMeshAgent)
                {
                    enemy.NavMeshAgent.OverrideAgent(chargeSpeed, 30f, 0.2f);
                    enemy.NavMeshAgent.SetDestination(victim.transform.position);
                    enemy.Rigidbody.OverrideFollowPosition(0.2f, enemy.Rigidbody.positionSpeedChase * 2f);
                }
                Face(victim.transform.position);
                yield return null;
            }
            strikeRunning = false;

            if (victim && FlatDist(victim) <= Plugin.AttackRange.Value + 1f && CanSee(victim))
                yield return Hurt(victim, Plugin.Harmless.Value ? 0 : 9999);

            if (victim && victim.deadSet && Plugin.ChainTransform.Value && phase == Phase.Body)
            {
                formViewID = victim.photonView.ViewID;
                if (enemyHealth)
                {
                    // new form: same share of health, scaled to the new player's max health
                    float share = Mathf.Clamp01(enemyHealth.healthCurrent / (float)bodyMax);
                    bodyMax = MaxHealthOf(victim);
                    enemyHealth.health = bodyMax;
                    enemyHealth.healthCurrent = Mathf.Max(1, Mathf.RoundToInt(share * bodyMax));
                    lastHealth = -1; // not a hit
                }
                chargeSpeed = SprintSpeedOf(victim);
                Send(nameof(SetFormRPC), RpcTarget.AllBuffered, formViewID);
            }
            attackCooldown = victim && victim.deadSet ? Plugin.AttackCooldown.Value : 6f;
            busy = false;
        }
    }
}
