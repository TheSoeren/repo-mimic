using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Mimic
{
    /// <summary>The parts of a copied avatar the game moves by script (all may be null).</summary>
    internal class SkinRig
    {
        public Transform jaw;
        public float jawMaxAngle = 45f;
        public Transform headUp, headSide, bodyTopUp, bodyTopSide;
        public Transform eyeLeft, eyeRight;
        public Transform leftArm;            // posed by PlayerAvatarLeftArm in the game
        public Vector3 flashlightPose;
        public Light flashlight;              // the copy's working flashlight beam
        public Transform legTwist;            // legs turn toward the walking direction
    }

    internal static class Visuals
    {
        /// <summary>
        /// Copies a player's avatar visuals (body, colour, cosmetics) into a puppet driven only
        /// by its Animator. Every game script on the copy is removed so it can't touch the real player.
        /// </summary>
        /// <param name="rig">the copy's script-driven parts: jaw, head, eyes</param>
        public static GameObject ClonePlayer(PlayerAvatar victim, Transform parent, List<Material> ownedMaterials, out SkinRig rig)
        {
            rig = new SkinRig();
            var visuals = victim.playerAvatarVisuals;
            if (!visuals) return null;

            // Instantiate under an inactive holder so no Awake/OnEnable/Start runs on the copy.
            var holder = new GameObject("MimicCloneHolder");
            holder.SetActive(false);
            var clone = Object.Instantiate(visuals.gameObject, holder.transform);
            clone.name = "MimicSkin";
            RestPose(clone.transform);

            // Find the script-driven parts on the original before the scripts are stripped from the copy.
            Transform Same(Transform original)
            {
                if (!original) return null;
                return Counterpart(visuals.transform, original, clone.transform);
            }
            var talk = visuals.GetComponentInChildren<PlayerAvatarTalkAnimation>(true);
            if (talk && talk.objectToRotate)
            {
                rig.jawMaxAngle = talk.rotationMaxAngle;
                rig.jaw = Same(talk.objectToRotate.transform);
            }
            rig.headUp = Same(visuals.headUpTransform);
            rig.headSide = Same(visuals.headSideTransform);
            rig.bodyTopUp = Same(visuals.bodyTopUpTransform);
            rig.bodyTopSide = Same(visuals.bodyTopSideTransform);
            rig.legTwist = Same(visuals.legTwistTransform);
            // lean/tilt are frozen at whatever the player was doing when copied: straighten them
            var lean = Same(visuals.leanTransform);
            if (lean) lean.localRotation = Quaternion.identity;
            var tilt = Same(visuals.tiltTransform);
            if (tilt) tilt.localRotation = Quaternion.identity;
            if (rig.legTwist) rig.legTwist.localRotation = Quaternion.identity;
            var eyes = visuals.GetComponentInChildren<PlayerEyes>(true);
            if (eyes)
            {
                rig.eyeLeft = Same(eyes.eyeLeft);
                rig.eyeRight = Same(eyes.eyeRight);
            }
            var leftArm = visuals.GetComponentInChildren<PlayerAvatarLeftArm>(true);
            if (leftArm)
            {
                rig.leftArm = Same(leftArm.leftArmTransform);
                rig.flashlightPose = leftArm.flashlightPose;
            }
            // Right hand: always empty and at rest, whatever the player was doing when copied
            // (no grabber claw, no beam, no map, no reach stretch).
            var rightArm = visuals.GetComponentInChildren<PlayerAvatarRightArm>(true);
            if (rightArm)
            {
                var claw = Same(rightArm.grabberClawParent);
                if (claw && claw != clone.transform) claw.gameObject.SetActive(false);
                var orb = Same(rightArm.grabberOrb);
                if (orb) orb.localScale = Vector3.one; // the orb stays: idle players have it too
                var arm = Same(rightArm.rightArmTransform);
                if (arm) arm.localEulerAngles = rightArm.basePose;
                var reach = Same(rightArm.rightArmParentTransform);
                if (reach) reach.localScale = Vector3.one;
                var map = rightArm.mapToolController ? Same(rightArm.mapToolController.VisualTransform) : null;
                if (map && map != clone.transform) map.gameObject.SetActive(false);
            }
            foreach (var line in clone.GetComponentsInChildren<LineRenderer>(true)) line.enabled = false; // grab beam

            var torch = victim.flashlightController;
            Transform hand = torch ? Same(torch.FollowTransformClient) : null;
            var torchInClone = torch ? Same(torch.transform) : null;
            if (torchInClone && torchInClone != clone.transform) Object.DestroyImmediate(torchInClone.gameObject); // rebuilt below

            StripScripts(clone);

            int layer = LayerMask.NameToLayer("Default");
            foreach (var t in clone.GetComponentsInChildren<Transform>(true))
            {
                if (layer >= 0) t.gameObject.layer = layer;
            }

            // copied mid hurt-flash, the materials would stay red for good
            var health = victim.playerHealth;
            int hurtAmount = health ? health.materialHurtAmount : 0;

            foreach (var r in clone.GetComponentsInChildren<Renderer>(true))
            {
                // the victim's own client renders their body as shadows-only; undo that
                r.shadowCastingMode = ShadowCastingMode.On;
                // own the materials so the original player's material lifecycle can't affect us
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!mats[i]) continue;
                    mats[i] = new Material(mats[i]);
                    if (hurtAmount != 0 && mats[i].HasProperty(hurtAmount)) mats[i].SetFloat(hurtAmount, 0f);
                    ownedMaterials.Add(mats[i]);
                }
                r.sharedMaterials = mats;
                if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
            }

            foreach (var ps in clone.GetComponentsInChildren<ParticleSystem>(true))
            {
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            clone.AddComponent<AnimationEventSink>();
            if (torch && hand) rig.flashlight = CloneFlashlight(torch, hand, holder.transform);

            clone.transform.SetParent(parent, false);
            clone.transform.localPosition = Vector3.zero;
            clone.transform.localRotation = Quaternion.identity;
            clone.transform.localScale = visuals.transform.lossyScale;
            Object.Destroy(holder);

            clone.SetActive(true);

            var anim = clone.GetComponent<Animator>();
            if (anim)
            {
                anim.enabled = true;
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.Rebind();
            }
            return clone;
        }

        /// <summary>
        /// Players carry their flashlight in the left hand, lit, the whole level. The game keeps it
        /// outside the avatar and moves it onto the hand every frame; the copy gets its own, held for good.
        /// </summary>
        private static Light CloneFlashlight(FlashlightController torch, Transform hand, Transform holder)
        {
            var copy = Object.Instantiate(torch.gameObject, holder);
            copy.name = "MimicFlashlight";
            Light beam = null;
            var spot = torch.spotlight;
            foreach (var c in copy.GetComponentsInChildren<MonoBehaviour>(true)) if (c) Object.DestroyImmediate(c);
            foreach (var c in copy.GetComponentsInChildren<Component>(true))
            {
                if (!c) continue;
                if (c is Collider || c is Rigidbody || c is AudioSource || c is Camera || c is AudioListener || c is Joint) Object.DestroyImmediate(c);
            }
            foreach (var t in copy.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = LayerMask.NameToLayer("Default");

            foreach (var r in copy.GetComponentsInChildren<MeshRenderer>(true))
            {
                // the real one has a shadow-only twin for the local player; keep just the visible mesh
                bool shadowsOnly = torch.meshShadows && r.name == torch.meshShadows.name;
                if (shadowsOnly) { Object.DestroyImmediate(r.gameObject); continue; }
                r.enabled = true;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            }
            foreach (var l in copy.GetComponentsInChildren<Light>(true))
            {
                if (spot && l.name == spot.name) beam = l;
                else l.enabled = false;
            }
            foreach (var b in copy.GetComponentsInChildren<Behaviour>(true))
                if (b && b.GetType().Name == "Halo") b.enabled = true;

            // the "hidden" animation offsets: put it fully in the hand
            if (torch.hideTransform)
            {
                var hide = Counterpart(torch.transform, torch.hideTransform, copy.transform);
                if (hide) { hide.localPosition = Vector3.zero; hide.localRotation = Quaternion.identity; }
            }

            copy.transform.SetParent(hand, false);
            copy.transform.localPosition = Vector3.zero;
            copy.transform.localRotation = Quaternion.identity;
            // the game sets its world scale to the hand's local scale
            var want = torch.FollowTransformClient.localScale;
            var have = hand.lossyScale;
            copy.transform.localScale = new Vector3(want.x / Mathf.Max(0.0001f, have.x), want.y / Mathf.Max(0.0001f, have.y), want.z / Mathf.Max(0.0001f, have.z));
            copy.SetActive(true);

            if (beam)
            {
                beam.enabled = true;
                beam.intensity = 1f;
            }
            else Plugin.Log.LogWarning("Mimic: the flashlight copy has no light.");
            return beam;
        }

        /// <summary>
        /// The copy is taken mid-motion (a leg lifted mid-step, crouched...). The Animator treats the pose it's bound
        /// in as the default for anything an animation doesn't key, so first put every part back into the
        /// player prefab's resting pose.
        /// </summary>
        private static void RestPose(Transform clone)
        {
            var prefab = PlayerController.instance ? PlayerController.instance.playerAvatarPrefab : null;
            var rest = prefab ? prefab.GetComponentInChildren<PlayerAvatarVisuals>(true) : null;
            if (!rest) { Plugin.Log.LogWarning("Mimic: player prefab not found; the copy keeps the pose it was copied in."); return; }
            int n = CopyPose(rest.transform, clone);
            Plugin.Log.LogDebug($"Mimic: reset {n} parts of the copy to the resting pose.");
        }

        /// <summary>
        /// Walks both hierarchies side by side. Parts are matched by name AND by which same-named
        /// sibling they are (left and right legs/eyes can share a name), and cosmetics the copy
        /// has extra are simply skipped.
        /// </summary>
        private static int CopyPose(Transform from, Transform to)
        {
            int n = 0;
            var seen = new Dictionary<string, int>();
            for (int i = 0; i < from.childCount; i++)
            {
                var f = from.GetChild(i);
                seen.TryGetValue(f.name, out int k);
                seen[f.name] = k + 1;
                var t = NthChildNamed(to, f.name, k);
                if (!t) continue;
                t.localRotation = f.localRotation;
                t.localPosition = f.localPosition;
                t.localScale = f.localScale; // crouching squashes the legs by scale: copied crouched, they'd stay gone
                n += 1 + CopyPose(f, t);
            }
            return n;
        }

        private static Transform NthChildNamed(Transform parent, string name, int nth)
        {
            for (int i = 0; i < parent.childCount; i++)
            {
                var c = parent.GetChild(i);
                if (c.name == name && nth-- == 0) return c;
            }
            return null;
        }

        /// <summary>The same part in an exact copy of root, found by child positions (names can repeat).</summary>
        private static Transform Counterpart(Transform root, Transform part, Transform copyRoot)
        {
            if (!part) return null;
            var indices = new List<int>();
            for (var cur = part; cur != root; cur = cur.parent)
            {
                if (!cur) return null; // not under root
                indices.Add(cur.GetSiblingIndex());
            }
            var result = copyRoot;
            for (int i = indices.Count - 1; i >= 0; i--)
            {
                if (indices[i] >= result.childCount) return null;
                result = result.GetChild(indices[i]);
            }
            return result;
        }

        private static void StripScripts(GameObject go)
        {
            // Dependents first (scripts, then audio filters, then the rest) so no destroy is
            // blocked by a [RequireComponent] on something still attached.
            foreach (var c in go.GetComponentsInChildren<MonoBehaviour>(true)) if (c) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponentsInChildren<AudioLowPassFilter>(true)) if (c) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponentsInChildren<AudioReverbFilter>(true)) if (c) Object.DestroyImmediate(c);
            foreach (var c in go.GetComponentsInChildren<Component>(true))
            {
                if (c is Joint) Object.DestroyImmediate(c);
            }
            foreach (var c in go.GetComponentsInChildren<Component>(true))
            {
                if (!c) continue;
                if (c is Collider || c is Rigidbody || c is AudioSource || c is Light || c is Camera || c is AudioListener)
                    Object.DestroyImmediate(c);
            }
        }
    }

    /// <summary>
    /// The player's animation clips fire events at PlayerAvatarVisuals methods. That script was
    /// stripped from the clone, so this receives them instead: footsteps are played, the rest ignored.
    /// </summary>
    internal class AnimationEventSink : MonoBehaviour
    {
        internal MimicSkin owner;

        public void DisableTumbleMoveAnimation(float _time) { }
        public void FootstepLight() { if (owner) owner.Footstep(Materials.SoundType.Light); }
        public void FootstepMedium() { if (owner) owner.Footstep(Materials.SoundType.Medium); }
        public void FootstepHeavy() { if (owner) owner.Footstep(Materials.SoundType.Heavy); }
        public void StandToCrouch() { }
        public void CrouchToStand() { }
        public void CrouchToCrawl() { }
        public void CrawlToCrouch() { }
        public void RightFootUp() { }
        public void RightFootUpSlow() { }
        public void RightFootDown() { }
        public void RightFootDownSlow() { }
        public void LeftFootUp() { }
        public void LeftFootUpSlow() { }
        public void LeftFootDown() { }
        public void LeftFootDownSlow() { }
        public void ApplyLocalVisibilityBody() { }
        public void ShowSelfOverride(float _time) { }
        public void JumpImpulse() { }
        public void PhysRidingCheck() { }
        public void PowerupJumpEffect() { }
        public void TumbleBreakFreeEffect() { }
    }
}
