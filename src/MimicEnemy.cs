using System.Collections;
using Photon.Pun;
using UnityEngine;

namespace Mimic
{
    /// <summary>
    /// The mimic. Sits on the root of its enemy prefab, next to EnemyParent, so it keeps running
    /// while the body is despawned. The game's enemy director spawns it like any enemy; from then on:
    ///  - item form: the enemy stays despawned and the mimic hides as a genuine valuable
    ///    (grabbable, value = HP, breaks like any valuable), see MimicEnemy.Item.cs;
    ///  - player form: the enemy spawns, wearing its victim's looks (MimicSkin) and stalking the
    ///    others, see MimicEnemy.Body.cs.
    /// The host decides everything; the looks and voice run on every client, driven by RPCs.
    /// </summary>
    public partial class MimicEnemy : MonoBehaviour
    {
        private enum Phase { Waiting, Item, Body, Dead }
        private Phase phase = Phase.Waiting;
        private bool busy;

        private EnemyParent enemyParent;
        private Enemy enemy;
        private EnemyHealth enemyHealth;
        private PhotonView view;
        private MimicSkin skin;

        private static bool Host => SemiFunc.IsMasterClientOrSingleplayer();

        private void Awake()
        {
            enemyParent = GetComponent<EnemyParent>();
            view = GetComponent<PhotonView>();
            skin = GetComponent<MimicSkin>();
            enemy = GetComponentInChildren<Enemy>(true);
            enemyHealth = GetComponentInChildren<EnemyHealth>(true);
        }

        private void Start()
        {
            if (Host) StartCoroutine(Begin());
        }

        private IEnumerator Begin()
        {
            // EnemyParent starts out "spawned" and despawns itself once its setup ran: wait for that.
            while (!LevelGenerator.Instance || !LevelGenerator.Instance.Generated) yield return null;
            float t = 0f;
            while (enemyParent.Spawned && t < 10f) { t += Time.deltaTime; yield return null; }

            grabImpossible = ScriptableObject.CreateInstance<GrabForce>();
            grabImpossible.amount = 100000f;
            grabFree = ScriptableObject.CreateInstance<GrabForce>();
            grabFree.amount = 0f;

            if (Plugin.StartSkinned.Value)
            {
                var players = Spots.Living();
                var floor = Spots.FindSpot(Plugin.SpawnInStartRoom.Value, false);
                if (players.Count > 0 && floor != null)
                {
                    var form = players[Random.Range(0, players.Count)];
                    Plugin.Log.LogInfo($"StartSkinned: mimic starts as {form.playerName}.");
                    Reveal(floor.Value, form);
                    yield break;
                }
            }
            var spot = Spots.FindItemSpot(Plugin.SpawnInStartRoom.Value, false);
            if (spot == null) { Plugin.Log.LogWarning("Mimic: no place to hide in this level; it sits this one out."); phase = Phase.Dead; yield break; }
            SpawnItem(spot.Value);
        }

        private void Update()
        {
            if (!Host) return;
            switch (phase)
            {
                case Phase.Item: KeepDespawned(); ItemTick(); break;
                case Phase.Body: BodyTick(); break;
                case Phase.Dead: if (!enemyParent.Spawned) enemyParent.DespawnedTimer = 1e6f; break;
            }
        }

        /// <summary>While it's an item, the enemy body stays away (the game would respawn it on a timer).</summary>
        private void KeepDespawned()
        {
            if (enemyParent.Spawned) enemyParent.Despawn();
            else enemyParent.DespawnedTimer = 1e6f;
        }

        private void Died(string how)
        {
            if (phase == Phase.Dead) return;
            phase = Phase.Dead;
            busy = false;
            StopAllCoroutines();
            Plugin.Log.LogInfo($"The mimic was killed ({how}).");
            Send(nameof(DiedRPC), RpcTarget.AllBuffered);
            if (enemyParent.Spawned) StartCoroutine(DropLoot());
        }

        private IEnumerator DropLoot()
        {
            // let the game's own death run first, then make sure it despawns (dropping its orb)
            yield return new WaitForSeconds(2f);
            if (enemyParent.Spawned) enemyParent.Despawn();
        }

        // ---- hearing: the game's enemy director tells every spawned enemy about noises -------------

        /// <summary>Wired in the prefab to EnemyStateInvestigate.onInvestigateTriggered (runs on every client).</summary>
        public void OnInvestigate()
        {
            if (!Host || !enemy.HasStateInvestigate) return;
            Hear(enemy.StateInvestigate.onInvestigateTriggeredPosition);
        }

        // ---- looks and voice, on every client ---------------------------------------------------

        private void Send(string rpc, RpcTarget target, params object[] args)
        {
            if (SemiFunc.IsMultiplayer()) view.RPC(rpc, target, args);
            else
            {
                switch (rpc)
                {
                    case nameof(SetFormRPC): SetFormRPC((int)args[0]); break;
                    case nameof(LungeRPC): LungeRPC(); break;
                    case nameof(SpeakRPC): SpeakRPC((int)args[0]); break;
                    case nameof(DiedRPC): DiedRPC(); break;
                }
            }
        }

        // Buffered: a player who joins mid-level gets the current form (and death) with the object.
        [PunRPC]
        private void SetFormRPC(int victimView, PhotonMessageInfo info = default)
        {
            if (SemiFunc.MasterOnlyRPC(info) && skin) skin.SetSkin(victimView);
        }

        [PunRPC]
        private void LungeRPC(PhotonMessageInfo info = default)
        {
            if (SemiFunc.MasterOnlyRPC(info) && skin) skin.Lunge();
        }

        [PunRPC]
        private void SpeakRPC(int seed, PhotonMessageInfo info = default)
        {
            if (SemiFunc.MasterOnlyRPC(info) && skin) skin.Speak(seed);
        }

        [PunRPC]
        private void DiedRPC(PhotonMessageInfo info = default)
        {
            if (SemiFunc.MasterOnlyRPC(info) && skin) skin.Die();
        }

        // ---- damage --------------------------------------------------------------------------

        private static IEnumerator Hurt(PlayerAvatar victim, int damage)
        {
            if (!victim || victim.deadSet || damage <= 0) yield break;
            int before = victim.playerHealth.health;
            victim.playerHealth.HurtOther(damage, Vector3.zero, false, -1);
            // applied on the victim's machine; wait for the death or the health update to come back
            float wait = 0f;
            while (wait < 2f && victim && !victim.deadSet && victim.playerHealth.health == before)
            {
                wait += Time.deltaTime;
                yield return null;
            }
            if (victim && !victim.deadSet) yield return new WaitForSeconds(0.25f); // a death RPC may trail
        }
    }
}
