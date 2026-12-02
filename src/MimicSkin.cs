using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Mimic
{
    /// <summary>
    /// On the mimic enemy's root, on every client: the player form's looks. The enemy has no looks of
    /// its own; a copy of the victim's avatar rides on its rigidbody, talks with their voice and shows
    /// their name. Driven by MimicEnemy's RPCs (SetSkin, Lunge, Speak, Die).
    /// </summary>
    public class MimicSkin : MonoBehaviour
    {
        internal Enemy enemy;
        private Transform skinRoot;
        private GameObject skin;
        private Animator skinAnimator;
        private Transform jaw;
        private Quaternion jawRest;
        private float jawMaxAngle = 45f;
        private SkinRig rig;
        private Quaternion armRot;
        private bool armInit;
        private Vector3 lookPoint;
        private float lookPitch, lookYaw, talkerTimer;
        private PlayerAvatar talker;
        private readonly float[] outBuf = new float[256];
        private AudioSource voice;
        private readonly List<Material> ownedMaterials = new List<Material>();
        private int formView = -1;
        private Vector3 lastPos;
        private Vector3 skinLocal, smoothPos;   // where the feet sit on the physics body, and the smoothed spot
        private Quaternion smoothRot = Quaternion.identity;
        private bool placed, moving, sprinting;
        private Vector3 velocity;               // smoothed walking velocity (world)
        private float headHeight = 1.5f;
        private float speed;
        private Vector3 lungeOffset;
        private bool dead;
        private MimicNameTag nameTag;
        private float nameCheckTimer;
        private readonly Materials.MaterialTrigger stepTrigger = new Materials.MaterialTrigger();
        private float lastStepEvent = -10f, stepTimer;

        private int pendingView = -1;     // a form whose player hasn't loaded yet (joined mid-level)
        private float pendingTimer;

        private void Awake()
        {
            enemy = GetComponentInChildren<Enemy>(true);
            var rb = GetComponentInChildren<EnemyRigidbody>(true);

            // The rigidbody floats at its centre; the avatar's feet go where the nav agent stands.
            var parent = rb ? rb.transform : transform;
            float feet = rb && enemy ? rb.transform.position.y - enemy.transform.position.y : 0f;
            skinRoot = new GameObject("MimicSkinRoot").transform;
            skinRoot.SetParent(parent, false);
            skinRoot.localPosition = skinLocal = new Vector3(0f, -feet / Mathf.Max(0.0001f, parent.lossyScale.y), 0f);

            var voiceGo = new GameObject("MimicVoice");
            voiceGo.transform.SetParent(skinRoot, false);
            voiceGo.transform.localPosition = new Vector3(0f, 1.4f, 0f);
            voice = voiceGo.AddComponent<AudioSource>();
            voice.playOnAwake = false;
            voice.spatialBlend = 1f;
            voice.dopplerLevel = 0f;
            voice.rolloffMode = AudioRolloffMode.Logarithmic;
            voice.minDistance = 1.5f;
            voice.maxDistance = 25f;
            lastPos = skinRoot.position;
        }

        public void SetSkin(int victimView)
        {
            var victim = SemiFunc.PlayerGetList().FirstOrDefault(p => p && p.photonView && p.photonView.ViewID == victimView);
            if (!victim)
            {
                if (pendingView != victimView) { pendingView = victimView; pendingTimer = 10f; }
                return; // retried from Update
            }
            pendingView = -1;

            if (skin) Destroy(skin);
            foreach (var m in ownedMaterials) if (m) Destroy(m);
            ownedMaterials.Clear();

            skin = Visuals.ClonePlayer(victim, skinRoot, ownedMaterials, out rig);
            jaw = rig.jaw;
            jawMaxAngle = rig.jawMaxAngle;
            if (!rig.headUp && !rig.headSide) Plugin.Log.LogWarning("Mimic: no head found on the copied avatar; it won't look around.");
            if (!rig.eyeLeft && !rig.eyeRight) Plugin.Log.LogWarning("Mimic: no eyes found on the copied avatar.");
            lookPoint = skinRoot.position + skinRoot.forward * 3f + Vector3.up * 1.5f;
            if (jaw) jawRest = jaw.localRotation;
            else Plugin.Log.LogWarning("Mimic: no jaw found on the copied avatar; it won't move its mouth.");
            skinAnimator = skin ? skin.GetComponent<Animator>() : null;
            var sink = skin ? skin.GetComponent<AnimationEventSink>() : null;
            if (sink) sink.owner = this;
            formView = victimView;

            float head = 1.5f;
            var vis = victim.playerAvatarVisuals;
            if (vis && vis.headLookAtTransform)
                head = Mathf.Clamp(vis.headLookAtTransform.position.y - vis.transform.position.y, 1f, 2.5f);
            headHeight = head;
            if (nameTag) nameTag.SetName(victim.playerName, head);
            else nameTag = MimicNameTag.Create(skinRoot, victim.playerName, head);
            CopyVoiceSettings(victim);
            Plugin.Log.LogInfo($"Mimic took the form of {victim.playerName}.");

            if (victim.isLocal && Plugin.ShareMyVoice.Value) VoiceBank.Share(victimView);
        }

        public void Lunge()
        {
            StartCoroutine(LungeFx());
            Speak(Random.Range(0, int.MaxValue));
        }

        public void Speak(int seed)
        {
            var me = PlayerAvatar.instance;
            if (me && me.photonView && me.photonView.ViewID == formView) VoiceBank.SyncLocal(formView);
            if (dead || formView < 0 || !voice || voice.isPlaying) return;
            var clip = VoiceBank.Pick(formView, seed);
            if (!clip) return;
            voice.volume = Plugin.VoiceVolume.Value;
            voice.clip = clip;
            voice.Play();
        }

        public void Die()
        {
            dead = true;
            if (voice) voice.Stop();
            if (nameTag) Destroy(nameTag.gameObject);
            if (rig != null && rig.flashlight) rig.flashlight.enabled = false;
            StartCoroutine(Collapse());
        }

        private IEnumerator Collapse()
        {
            // the body sinks into the floor, then it's gone
            float t = 0f;
            while (t < 1.2f && skin)
            {
                t += Time.deltaTime;
                skin.transform.localPosition = Vector3.down * t * 1.5f;
                skin.transform.localScale = Vector3.one * Mathf.Lerp(1f, 0.6f, t / 1.2f);
                yield return null;
            }
            if (skin) Destroy(skin);
        }

        private void CopyVoiceSettings(PlayerAvatar victim)
        {
            var src = victim.voiceChat ? victim.voiceChat.audioSource : null;
            if (!src) return;
            voice.outputAudioMixerGroup = src.outputAudioMixerGroup;
            voice.rolloffMode = src.rolloffMode;
            voice.minDistance = src.minDistance;
            voice.maxDistance = src.maxDistance;
            voice.spread = src.spread;
            if (src.rolloffMode == AudioRolloffMode.Custom)
                voice.SetCustomCurve(AudioSourceCurveType.CustomRolloff, src.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
            voice.spatialBlend = 1f;
        }

        private void Update()
        {
            if (pendingView >= 0)
            {
                if ((pendingTimer -= Time.deltaTime) <= 0f) { Plugin.Log.LogWarning($"Mimic: player {pendingView} not found for its form."); pendingView = -1; }
                else SetSkin(pendingView);
            }
            if (!skinRoot) return;
            bool grabbed = enemy && enemy.Rigidbody && enemy.Rigidbody.grabbed;

            var pos = smoothPos;
            var delta = pos - lastPos;
            delta.y = 0f;
            lastPos = pos;
            if (Time.deltaTime > 0f)
            {
                speed = Mathf.Lerp(speed, delta.magnitude / Time.deltaTime, 10f * Time.deltaTime);
                velocity = Vector3.Lerp(velocity, delta / Time.deltaTime, 10f * Time.deltaTime);
            }

            if (skin && !dead)
            {
                skin.transform.localPosition = lungeOffset;
                // hysteresis, so stop-and-go following doesn't flicker between walk and idle
                moving = !grabbed && (moving ? speed > 0.2f : speed > 0.6f);
                bool sprint = moving && (sprinting ? speed > 3.2f : speed > 4f);
                if (skinAnimator)
                {
                    skinAnimator.SetBool("Moving", moving);
                    if (sprint && !sprinting) skinAnimator.SetTrigger("SprintingImpulse");
                    skinAnimator.SetBool("Sprinting", sprint);
                    // nothing else a player can be doing applies to the copy
                    skinAnimator.SetBool("Crouching", false);
                    skinAnimator.SetBool("Crawling", false);
                    skinAnimator.SetBool("Grabbing", false);
                    skinAnimator.SetBool("Sliding", false);
                    skinAnimator.SetBool("Tumbling", false);
                    skinAnimator.SetBool("TumblingMove", false);
                    skinAnimator.SetBool("Jumping", false);
                    skinAnimator.SetBool("Falling", false);
                }
                sprinting = sprint;

                // the walk animation fires footstep events; if it doesn't, step on a timer
                if (moving && Time.time - lastStepEvent > 1f && (stepTimer -= Time.deltaTime) <= 0f)
                {
                    stepTimer = Mathf.Clamp(0.9f / Mathf.Max(0.5f, speed), 0.25f, 0.6f);
                    PlayStep(Materials.SoundType.Light);
                }
            }
            NameCheck();
        }

        /// <summary>Called by the copied avatar's walk animation.</summary>
        internal void Footstep(Materials.SoundType type)
        {
            lastStepEvent = Time.time;
            PlayStep(type);
        }

        private void PlayStep(Materials.SoundType type)
        {
            if (dead || !skinRoot || !Materials.Instance) return;
            if (enemy && enemy.Rigidbody && enemy.Rigidbody.grabbed) return;
            Materials.Instance.Impulse(skinRoot.position, Vector3.down, type, true, true, stepTrigger, Materials.HostType.OtherPlayer);
        }

        /// <summary>Same rule as the game's PlayerNameChecker: look at it for a moment and its name shows.</summary>
        private void NameCheck()
        {
            if (!nameTag) return;
            nameTag.hidden = dead || !skin || (enemy && enemy.EnemyParent && !enemy.EnemyParent.Spawned);
            if ((nameCheckTimer -= Time.deltaTime) > 0f) return;
            nameCheckTimer = 0.25f;
            if (nameTag.hidden || !GameDirector.instance || GameDirector.instance.currentState != GameDirector.gameState.Main) return;
            if ((Map.Instance && Map.Instance.Active) || (GameplayManager.instance && !GameplayManager.instance.playerNames)) return;
            var cam = Camera.main;
            if (!cam) return;

            var origin = cam.transform.position;
            var fwd = cam.transform.forward;
            for (float h = 0.3f; h <= 1.7f; h += 0.35f)
            {
                var p = skinRoot.position + Vector3.up * h;
                var to = p - origin;
                float along = Vector3.Dot(to, fwd);
                if (along <= 0f || along > 15f) continue;
                if ((to - fwd * along).magnitude > 0.55f) continue; // the game sphere-casts 0.25 m against a ~0.3 m wide body
                if (Blocked(origin, p)) continue;
                nameTag.Show();
                return;
            }
        }

        private bool Blocked(Vector3 from, Vector3 to)
        {
            var dir = to - from;
            int mask = SemiFunc.LayerMaskGetVisionObstruct() & ~LayerMask.GetMask("Player");
            foreach (var hit in Physics.RaycastAll(from, dir, dir.magnitude, mask, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider.transform.IsChildOf(transform)) continue; // its own body
                if (hit.distance < dir.magnitude - 0.4f) return true;
            }
            return false;
        }

        /// <summary>
        /// The physics body it rides on wobbles and corrects itself constantly (it's pushed around by
        /// forces). Follow it smoothly and stay upright, so the player copy walks like a player.
        /// </summary>
        private void Place()
        {
            var parent = skinRoot.parent;
            if (!parent) return;
            var target = parent.TransformPoint(skinLocal);
            var fwd = Vector3.ProjectOnPlane(parent.forward, Vector3.up);
            var rot = fwd.sqrMagnitude > 0.001f ? Quaternion.LookRotation(fwd) : smoothRot;
            bool grabbed = enemy && enemy.Rigidbody && enemy.Rigidbody.grabbed;

            float dt = Time.deltaTime;
            if (!placed || (target - smoothPos).sqrMagnitude > 4f) { smoothPos = target; smoothRot = rot; placed = true; } // first frame / teleport
            else
            {
                var p = Vector3.Lerp(smoothPos, target, 1f - Mathf.Exp(-18f * dt));
                p.y = Mathf.Lerp(smoothPos.y, target.y, 1f - Mathf.Exp(-8f * dt)); // vertical bobbing is the worst
                smoothPos = p;
                smoothRot = Quaternion.Slerp(smoothRot, rot, 1f - Mathf.Exp(-10f * dt));
            }
            if (grabbed) skinRoot.SetPositionAndRotation(target, parent.rotation); // held/thrown: show it tumbling
            else skinRoot.SetPositionAndRotation(smoothPos, smoothRot);
        }

        private void LateUpdate()
        {
            if (skinRoot) Place();
            if (!skin || dead) return;
            Look();
            // same mouth motion as PlayerAvatarTalkAnimation, driven by the mimic's own voice output
            if (!jaw) return;
            float loud = 0f;
            if (voice && voice.isPlaying)
            {
                voice.GetOutputData(outBuf, 0);
                for (int i = 0; i < outBuf.Length; i++) loud += Mathf.Abs(outBuf[i]);
                loud /= outBuf.Length;
                loud /= Mathf.Max(0.05f, voice.volume); // output data includes the volume
            }
            float x = loud > 0.005f ? Mathf.Lerp(0f, -jawMaxAngle, loud * 4f) : 0f;
            jaw.localRotation = Quaternion.Slerp(jaw.localRotation, jawRest * Quaternion.Euler(x, 0f, 0f), Mathf.Min(1f, 100f * Time.deltaTime));
        }

        // ---- head and eyes: the same rules the game uses for players (PlayerEyes / PlayerAvatarVisuals) ----

        private Vector3 HeadPos => skinRoot.position + Vector3.up * headHeight; // fixed point: turning the head mustn't move it

        /// <summary>Where a player's eyes would go: whoever talks nearby, else the closest player in front, else idle.</summary>
        private Vector3 PickLookPoint()
        {
            var me = skinRoot.position;
            var players = SemiFunc.PlayerGetList().Where(p => p && !p.isDisabled && p.photonView && p.photonView.ViewID != formView).ToList();

            foreach (var p in players)
            {
                if (!p.voiceChat || !p.voiceChat.isTalking) continue;
                if (Vector3.Distance(me, p.transform.position) < 6f) { talker = p; talkerTimer = Random.Range(2f, 4f); }
            }
            if (talker && (talkerTimer -= Time.deltaTime) > 0f && !talker.isDisabled) return Eye(talker);
            talker = null;

            PlayerAvatar near = null;
            float best = 8f;
            foreach (var p in players)
            {
                var to = p.transform.position - me;
                float d = to.magnitude;
                if (d < best && Vector3.Angle(skinRoot.forward, new Vector3(to.x, 0f, to.z)) < 100f) { best = d; near = p; }
            }
            if (near) return Eye(near);

            // idle: drift around in front
            float t = Time.time * 0.25f + GetInstanceID() * 0.1f;
            var drift = new Vector3((Mathf.PerlinNoise(t, 0f) - 0.5f) * 3f, (Mathf.PerlinNoise(0f, t) - 0.5f) * 1.2f, 0f);
            return skinRoot.TransformPoint(new Vector3(drift.x, 1.5f + drift.y, 4f));
        }

        private static Vector3 Eye(PlayerAvatar p) =>
            p.PlayerVisionTarget && p.PlayerVisionTarget.VisionTransform ? p.PlayerVisionTarget.VisionTransform.position : p.transform.position + Vector3.up * 1.5f;

        private void Look()
        {
            if (rig == null) return;
            float dt = Time.deltaTime;
            lookPoint = Vector3.Lerp(lookPoint, PickLookPoint(), Mathf.Min(1f, 8f * dt));

            // head: up/down and sideways, at most 40 degrees off the body like a player's head
            var local = skinRoot.InverseTransformDirection(lookPoint - HeadPos);
            float yaw = Mathf.Clamp(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, -40f, 40f);
            float pitch = Mathf.Clamp(-Mathf.Atan2(local.y, new Vector2(local.x, local.z).magnitude) * Mathf.Rad2Deg, -75f, 85f);
            float k = Mathf.Min(1f, 6f * dt);
            lookYaw = Mathf.Lerp(lookYaw, yaw, k);
            lookPitch = Mathf.Lerp(lookPitch, pitch, k);
            if (rig.bodyTopUp) rig.bodyTopUp.localRotation = Quaternion.Euler(lookPitch * 0.25f, 0f, 0f);
            if (rig.headUp) rig.headUp.localRotation = Quaternion.Euler(lookPitch * 0.5f, 0f, 0f);
            if (rig.bodyTopSide) rig.bodyTopSide.localRotation = Quaternion.Euler(0f, lookYaw * 0.25f, 0f);
            if (rig.headSide) rig.headSide.localRotation = Quaternion.Euler(0f, lookYaw * 0.5f, 0f);

            // flashlight arm: the game's flashlight pose, tilted with the head like a player's (sprung like theirs)
            if (rig.leftArm)
            {
                var pose = Quaternion.Euler(rig.flashlightPose.x, rig.flashlightPose.y - lookPitch * 0.5f, rig.flashlightPose.z);
                armRot = armInit ? Quaternion.Slerp(armRot, pose, 1f - Mathf.Exp(-12f * dt)) : pose;
                armInit = true;
                rig.leftArm.localRotation = armRot;
            }

            // legs point where it walks, the body where it looks (the game's leg twist)
            if (rig.legTwist)
            {
                var walk = skinRoot.InverseTransformDirection(velocity);
                walk.y = 0f;
                var want = moving && walk.magnitude > 0.1f ? Quaternion.LookRotation(walk, Vector3.up) : Quaternion.identity;
                rig.legTwist.localRotation = Quaternion.Slerp(rig.legTwist.localRotation, want, 1f - Mathf.Exp(-10f * dt));
            }
            if (rig.flashlight)
                rig.flashlight.intensity = RoundDirector.instance && RoundDirector.instance.allExtractionPointsCompleted ? 3.5f : 1f;

            // eyes: the rest of the way, at most 30 degrees off where the head points
            AimEye(rig.eyeLeft, ref eyeDirLeft, dt);
            AimEye(rig.eyeRight, ref eyeDirRight, dt);
        }

        // Smoothed in head space and kept here: reading eye.rotation back would start from whatever
        // the animator wrote this frame, which jitters with the frame time.
        private Vector3 eyeDirLeft = Vector3.forward, eyeDirRight = Vector3.forward;

        private void AimEye(Transform eye, ref Vector3 smoothed, float dt)
        {
            if (!eye) return;
            var head = rig.headSide ? rig.headSide : skinRoot;
            var want = head.InverseTransformDirection(lookPoint - eye.position).normalized;
            want = Vector3.RotateTowards(Vector3.forward, want, 30f * Mathf.Deg2Rad, 0f);
            smoothed = Vector3.Slerp(smoothed, want, Mathf.Min(1f, 15f * dt));
            eye.rotation = Quaternion.LookRotation(head.TransformDirection(smoothed), head.up);
        }

        private IEnumerator LungeFx()
        {
            float t = 0f;
            while (t < 0.35f)
            {
                t += Time.deltaTime;
                lungeOffset = Vector3.forward * Mathf.Sin(t / 0.35f * Mathf.PI) * 0.8f;
                yield return null;
            }
            lungeOffset = Vector3.zero;
        }

        private void OnDestroy()
        {
            if (nameTag) Destroy(nameTag.gameObject);
            foreach (var m in ownedMaterials) if (m) Destroy(m);
            ownedMaterials.Clear();
        }
    }
}
