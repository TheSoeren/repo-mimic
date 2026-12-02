using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace Mimic.Editor
{
    /// <summary>
    /// Builds the mimic enemy: a prefab made of the components every enemy in the game shares
    /// (physics body, health, grab, stun, navmesh, vision, hearing) plus the mod's own MimicEnemy
    /// (the brain) and MimicSkin (its looks), an EnemySetup for the game's enemy director, and the
    /// REPOLib EnemyContent that registers it. Exports them as the "mimic" asset bundle.
    ///
    /// The layout and values follow the game's own enemies (the Reaper in particular), with a
    /// player-sized hitbox. Game types come from the generated stubs (Assets/GameStubs), the mod's
    /// from Assets/ModAssemblies; all are looked up by name, so this compiles on its own.
    ///
    /// Run through tools/build.sh, or from the menu (Mimic > Build Bundle).
    /// </summary>
    public static class MimicBundleBuilder
    {
        public const string BundleName = "mimic";
        public const string PrefabName = "Enemy - Mimic";        // network id "Enemies/Enemy - Mimic" (REPOLib)
        public const string SetupName = "Enemy - Mimic";          // must be unique among all enemies
        public const string ContentName = "Mimic Content";        // loaded by name in Plugin.cs
        private const string Folder = "Assets/Mimic";
        private static string PrefabPath => $"{Folder}/{PrefabName}.prefab";
        private static string ContentPath => $"{Folder}/{ContentName}.asset";

        // Body size, in metres. The feet are at the nav agent (y = 0); the physics body floats at its centre.
        private const float Height = 1.6f;
        private const float Radius = 0.35f;
        private const float Mid = Height / 2f;

        // The navmesh agent type every humanoid enemy in the game walks on.
        private const int AgentTypeId = -334000983;

        [MenuItem("Mimic/Build Bundle")]
        public static void Build()
        {
            try
            {
                BuildPrefab();
                BuildBundle();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
        }

        // ---- prefab ---------------------------------------------------------------------------

        private static void BuildPrefab()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", "Mimic");

            var slippery = Asset(new PhysicsMaterial("Mimic Slippery")
            {
                dynamicFriction = 0.015f, staticFriction = 0.015f, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum, bounceCombine = PhysicsMaterialCombine.Minimum,
            });
            var grabbed = Asset(new PhysicsMaterial("Mimic Grabbed")
            {
                dynamicFriction = 0.25f, staticFriction = 0.05f, bounciness = 0.3f,
                frictionCombine = PhysicsMaterialCombine.Average, bounceCombine = PhysicsMaterialCombine.Average,
            });
            var grabForce = ScriptableAsset("GrabForce", "Mimic Grab Force", ("amount", 16f));      // replaced at runtime (BodyStrength)
            var physAttribute = ScriptableAsset("PhysAttribute", "Mimic Phys Attribute", ("mass", 3f));
            var durability = ScriptableAsset("Durability", "Mimic Durability", ("fragility", 50f), ("durability", 100f));

            var root = new GameObject(PrefabName);
            try
            {
                var enable = Child(root, "Enable", Vector3.zero);

                // Controller: the enemy itself, walking on the navmesh. The physics body chases its "Follow" point.
                var controller = Child(enable, "Controller", Vector3.zero);
                var follow = Child(controller, "Follow", new Vector3(0f, Mid, 0f));

                // Rigidbody: what players grab, hit and throw.
                var body = Child(enable, "Rigidbody", new Vector3(0f, Mid, 0f));
                body.tag = "Enemy";
                var collider = Child(body, "Collider", Vector3.zero);
                var playerCollision = Child(body, "Player Collision", new Vector3(0f, -0.2f, 0f), layer: 18); // PlayerOnlyCollision
                var grounded = Child(body, "Grounded", Vector3.zero, layer: 13);                               // CollisionCheck
                var center = Child(body, "Center", Vector3.zero);
                var head = Child(body, "Head", new Vector3(0f, Mid - 0.25f, 0f));
                var vision = Child(body, "Vision", new Vector3(0f, Mid - 0.25f, 0.1f));
                var onScreen = Child(body, "On Screen Point", new Vector3(0f, 0.2f, 0f));
                var mesh = Child(body, "Mesh", new Vector3(0f, -Mid, 0f));                                      // the mod puts the player's avatar here
                Child(body, "Feet Transform", new Vector3(0f, -Mid, 0f));

                // --- root
                var rootView = Add(root, "Photon.Pun.PhotonView");
                var parent = Add(root, "EnemyParent");
                var brain = Add(root, "Mimic.MimicEnemy");   // on the root: keeps running while the body is despawned
                Add(root, "Mimic.MimicSkin");
                Set(parent,
                    ("enemyName", "Mimic"),
                    ("difficulty", 1),                 // Difficulty2: picked among the medium enemies, drops a medium orb
                    ("EnableObject", enable),
                    ("SpawnedTimeMin", 100000f),       // never leaves on its own; the mod decides
                    ("SpawnedTimeMax", 100000f),
                    ("DespawnedTimeMin", 1f),
                    ("DespawnedTimeMax", 1f));
                Observe(rootView);

                // --- controller
                var controllerView = Add(controller, "Photon.Pun.PhotonView");
                var enemy = Add(controller, "Enemy");
                var health = Add(controller, "EnemyHealth");
                Add(controller, "EnemyStateSpawn");
                var despawn = Add(controller, "EnemyStateDespawn");
                Add(controller, "EnemyStateStunned");
                var playerDistance = Add(controller, "EnemyPlayerDistance");
                var enemyOnScreen = Add(controller, "EnemyOnScreen");
                var playerRoom = Add(controller, "EnemyPlayerRoom");
                var enemyVision = Add(controller, "EnemyVision");
                var investigate = Add(controller, "EnemyStateInvestigate");
                var agent = controller.AddComponent<NavMeshAgent>();
                Add(controller, "EnemyNavMeshAgent");

                Set(enemy,
                    ("Type", 2),                       // EnemyType.Medium: player-sized
                    ("CenterTransform", center.transform),
                    ("KillLookAtTransform", head.transform),
                    ("SightingStinger", false),        // it pretends to be a player: no music cue
                    ("EnemyNearMusic", false));
                Set(health,
                    ("health", 100),                   // replaced at runtime by the copied player's max health
                    ("impactHurt", true),
                    ("impactLightDamage", 5),
                    ("impactMediumDamage", 15),
                    ("impactHeavyDamage", 35),
                    ("objectHurt", true),
                    ("objectHurtMultiplier", 1f),
                    ("objectHurtStun", true),
                    ("meshParent", mesh.transform),
                    ("spawnValuable", true),
                    ("spawnValuableMax", 3));
                Set(despawn, ("StuckDespawn", false), ("ChaseDespawn", false));
                Set(playerDistance, ("CheckTransform", center.transform));
                // Hearing: the director tells spawned enemies about noises; OnlyEvent = just the event, no own movement.
                Set(investigate, ("OnlyEvent", true), ("rangeMultiplier", 1f));
                Listen(investigate, "onInvestigateTriggered", brain, "OnInvestigate");
                Set(enemyOnScreen, ("points", new Object[] { onScreen.transform }), ("maxDistance", 20f));
                Set(enemyVision,
                    ("VisionTransform", vision.transform),
                    ("VisionDistance", 10f),
                    ("VisionDistanceClose", 2f),
                    ("VisionDistanceCloseCrouch", 1f),
                    ("VisionDotStanding", 0.3f),
                    ("VisionDotCrouch", 0.6f),
                    ("VisionDotCrawl", 0.9f),
                    ("VisionsToTrigger", 3));
                Set(agent,
                    ("m_AgentTypeID", AgentTypeId),
                    ("m_Radius", 0.5f),
                    ("m_Height", Height),
                    ("m_Speed", 0.5f),
                    ("m_Acceleration", 30f),
                    ("m_AngularSpeed", 999f),
                    ("m_StoppingDistance", 0f),
                    ("avoidancePriority", 10),
                    ("m_ObstacleAvoidanceType", 0));

                // --- physics body
                var bodyView = Add(body, "Photon.Pun.PhotonView");
                Add(body, "Photon.Pun.PhotonTransformView");
                var enemyRb = Add(body, "EnemyRigidbody");
                Add(body, "PhysGrabObject");
                var notValuable = Add(body, "NotValuableObject");
                var roomCheck = Add(body, "RoomVolumeCheck");
                var impact = Add(body, "PhysGrabObjectImpactDetector");
                var rb = body.GetComponent<Rigidbody>() ? body.GetComponent<Rigidbody>() : body.AddComponent<Rigidbody>();
                var enemyGrounded = Add(body, "EnemyGrounded");
                var jump = Add(body, "EnemyJump");

                var capsule = collider.AddComponent<CapsuleCollider>();
                capsule.direction = 1;
                capsule.radius = Radius;
                capsule.height = Height;
                capsule.sharedMaterial = slippery;
                Add(collider, "PhysGrabObjectCollider");

                var blocker = playerCollision.AddComponent<CapsuleCollider>();
                blocker.direction = 1;
                blocker.radius = Radius - 0.05f;
                blocker.height = Height - 0.4f;
                blocker.sharedMaterial = slippery;
                Add(playerCollision, "PhysGrabObjectCollider");

                var feet = grounded.AddComponent<BoxCollider>();
                feet.isTrigger = true;
                feet.size = new Vector3(0.3f, 0.23f, 0.3f);
                feet.center = new Vector3(0f, -Mid - 0.04f, 0f);

                rb.mass = 3f;
                rb.linearDamping = 0f;
                rb.angularDamping = 0.05f;
                rb.useGravity = true;
                rb.isKinematic = false;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

                Set(enemyRb,
                    ("enemy", enemy),
                    ("followTarget", follow.transform),
                    ("gravity", true),
                    ("customGravity", 20f),
                    ("grabForceNeeded", grabForce),
                    ("grabTimeNeeded", 0.5f),
                    ("grabStun", true),
                    ("grabOverride", true),
                    ("grabStrengthTime", 1f),
                    ("hasShakeRelease", true),
                    ("grabTimeMax", 3f),
                    ("positionSpeedIdle", 5f),
                    ("positionSpeedLerpIdle", 30f),
                    ("positionSpeedChase", 5f),
                    ("positionSpeedLerpChase", 30f),
                    ("rotationSpeedIdle", 1f),
                    ("rotationSpeedChase", 1f),
                    ("rotationSpeedDamping", 2f),
                    ("distanceWarpIdle", 1f),
                    ("distanceWarpChase", 2f),
                    ("notMovingDistance", 0.5f),
                    ("stunFromFall", true),
                    ("stunMassOverride", true),
                    ("stunMassOverrideMultiplier", 1.5f),
                    ("speedResetCurve", AnimationCurve.EaseInOut(0f, 0f, 1f, 1f)),
                    ("stunResetSpeed", 10f),
                    ("ColliderMaterialDefault", slippery),
                    ("ColliderMaterialDisabled", slippery),
                    ("ColliderMaterialStunned", grabbed),
                    ("ColliderMaterialGrabbed", grabbed),
                    ("ColliderMaterialJumping", slippery),
                    ("playerCollision", blocker),
                    ("impactShakeLight", 0.25f),
                    ("impactShakeMedium", 0.5f),
                    ("impactShakeHeavy", 1f),
                    ("impactFragility", 1f));
                Set(notValuable,
                    ("physAttributePreset", physAttribute),
                    ("durabilityPreset", durability),          // audioPreset is filled in at runtime from the game's own
                    ("audioPresetPitch", 1f));
                Set(roomCheck,
                    ("Continuous", true),
                    ("CheckPosition", Vector3.zero),
                    ("currentSize", new Vector3(Radius * 2f, Height, Radius * 2f)));
                Set(impact,
                    ("particleDisable", true),
                    ("slidingDisable", true),
                    ("destroyInvestigate", true),
                    ("indestructibleBreakEffects", true),
                    ("canHurtLogic", true),
                    ("fragility", 50f),
                    ("durability", 100f));
                // Being slammed hurts it, the way it hurts every enemy.
                Listen(impact, "onBreakLight", enemyRb, "LightImpact");
                Listen(impact, "onBreakMedium", enemyRb, "MediumImpact");
                Listen(impact, "onBreakHeavy", enemyRb, "HeavyImpact");
                Set(enemyGrounded, ("enemy", enemy), ("boxCollider", feet));
                Set(jump,
                    ("enemy", enemy),
                    ("surfaceJump", false),
                    ("stuckJump", true),
                    ("stuckJumpCount", 5),
                    ("stuckJumpForceUp", 20f),
                    ("stuckJumpForceSide", 2f),
                    ("gapJump", true),
                    ("gapJumpForceUp", 15f),
                    ("gapJumpForceForward", 25f));
                Set(playerRoom, ("RoomVolumeCheck", roomCheck));

                Observe(controllerView);
                Observe(bodyView);

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath, out bool ok);
                if (!ok) throw new Exception("Could not save " + PrefabPath);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
            // The game's enemy director picks enemies by EnemySetup; REPOLib registers it from the EnemyContent.
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            var setup = ScriptableAsset("EnemySetup", SetupName, ("status", 1)); // Finalized; spawnObjects are filled in by REPOLib
            var content = ScriptableObject.CreateInstance(GameType("REPOLib.Objects.Sdk.EnemyContent"));
            content.name = ContentName;
            AssetDatabase.CreateAsset(content, ContentPath);
            Set(content, ("_setup", setup), ("_spawnObjects", new Object[] { prefab }));

            AssetDatabase.SaveAssets();
            Debug.Log("Mimic: built " + PrefabPath);
        }

        // ---- bundle ---------------------------------------------------------------------------

        private static void BuildBundle()
        {
            string outDir = Path.Combine("Library", "MimicBundle");
            Directory.CreateDirectory(outDir);
            var builds = new[]
            {
                new AssetBundleBuild
                {
                    assetBundleName = BundleName,
                    assetNames = new[] { ContentPath, PrefabPath },
                    addressableNames = new[] { ContentName, PrefabName },
                },
            };
            // The game is a Windows build (Proton runs that same build on Linux).
            var manifest = BuildPipeline.BuildAssetBundles(outDir, builds,
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
                BuildTarget.StandaloneWindows64);
            if (!manifest) throw new Exception("Asset bundle build failed.");

            string target = Path.GetFullPath(Path.Combine("..", "build", BundleName + ".bundle"));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(Path.Combine(outDir, BundleName), target, true);
            Debug.Log("Mimic: wrote " + target);
        }

        // ---- helpers --------------------------------------------------------------------------

        private static Type GameType(string name)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = asm.GetType(name, false);
                if (t != null) return t;
            }
            throw new Exception($"Type {name} not found: add it as a --root in tools/build.sh (game types), or check Assets/ModAssemblies.");
        }

        private static GameObject Child(GameObject parent, string name, Vector3 localPos, int layer = 0)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent.transform, false);
            go.transform.localPosition = localPos;
            return go;
        }

        private static Component Add(GameObject go, string typeName)
        {
            var type = GameType(typeName);
            var c = go.GetComponent(type);
            if (!c) c = go.AddComponent(type);
            if (!c) throw new Exception($"Could not add {typeName} to {go.name}.");
            return c;
        }

        private static T Asset<T>(T obj) where T : Object
        {
            AssetDatabase.CreateAsset(obj, $"{Folder}/{obj.name}.asset");
            return obj;
        }

        private static Object ScriptableAsset(string typeName, string name, params (string, object)[] values)
        {
            var so = ScriptableObject.CreateInstance(GameType(typeName));
            so.name = name;
            Asset(so);
            Set(so, values);
            return so;
        }

        /// <summary>Sets serialized fields by name; a missing name fails the build rather than going unnoticed.</summary>
        private static void Set(Object target, params (string name, object value)[] values)
        {
            var so = new SerializedObject(target);
            foreach (var (name, value) in values)
            {
                var p = so.FindProperty(name) ?? throw new Exception($"{target.GetType().Name} has no serialized field '{name}'.");
                switch (value)
                {
                    case bool b: p.boolValue = b; break;
                    case int i: p.intValue = i; break;
                    case float f: p.floatValue = f; break;
                    case string s: p.stringValue = s; break;
                    case Vector3 v: p.vector3Value = v; break;
                    case AnimationCurve curve: p.animationCurveValue = curve; break;
                    case GameObject go when p.propertyType == SerializedPropertyType.ObjectReference: p.objectReferenceValue = go; break;
                    case Object o: p.objectReferenceValue = o; break;
                    case Object[] list:
                        p.arraySize = list.Length;
                        for (int k = 0; k < list.Length; k++) p.GetArrayElementAtIndex(k).objectReferenceValue = list[k];
                        break;
                    default: throw new Exception($"Can't set {target.GetType().Name}.{name} to {value?.GetType().Name ?? "null"}.");
                }
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>A PhotonView syncs every component on its object that implements IPunObservable.</summary>
        private static void Observe(Component view)
        {
            var observable = GameType("Photon.Pun.IPunObservable");
            var observed = view.GetComponents<Component>().Where(c => c && observable.IsInstanceOfType(c)).Cast<Object>().ToArray();
            Set(view,
                ("ObservedComponents", observed),
                ("observableSearch", 2),     // AutoFindAll
                ("Synchronization", 3),      // UnreliableOnChange
                ("OwnershipTransfer", 0));   // Fixed: the host owns it
        }

        private static void Listen(Component source, string eventField, Component target, string method)
        {
            var field = source.GetType().GetField(eventField, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        ?? throw new Exception($"{source.GetType().Name} has no event '{eventField}'.");
            var ev = (UnityEvent)field.GetValue(source);
            if (ev == null) { ev = new UnityEvent(); field.SetValue(source, ev); }
            var call = (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), target, method);
            UnityEventTools.AddPersistentListener(ev, call);
            EditorUtility.SetDirty(source);
        }
    }
}
