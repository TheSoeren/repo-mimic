using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using REPOLib;
using REPOLib.Modules;
using REPOLib.Objects.Sdk;
using UnityEngine;

namespace Mimic
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency("REPOLib", BepInDependency.DependencyFlags.HardDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "mimic.repolib";
        public const string Name = "Mimic";
        public const string Version = "1.1.2";

        /// <summary>The asset bundle next to the DLL: the enemy prefab, its EnemySetup and REPOLib EnemyContent.</summary>
        private const string BundleFile = "mimic.bundle";
        private const string ContentName = "Mimic Content";
        private const string PrefabName = "Enemy - Mimic";

        internal static ManualLogSource Log;

        /// <summary>The mimic's enemy setup, once the bundle is loaded (registered with the game by REPOLib).</summary>
        internal static EnemySetup Setup;

        // Spawning
        internal static ConfigEntry<float> SpawnChance;
        // Behaviour
        internal static ConfigEntry<int> DisguiseDamage;
        internal static ConfigEntry<float> ShakeTime;
        internal static ConfigEntry<float> BodyStrength;
        internal static ConfigEntry<bool> RelocateAfterMiss;
        internal static ConfigEntry<float> RelocateMinDistance;
        internal static ConfigEntry<float> MoveSpeed;
        internal static ConfigEntry<float> DetectionRadius;
        internal static ConfigEntry<float> FollowDistance;
        internal static ConfigEntry<float> AttackRange;
        internal static ConfigEntry<float> IsolationRadius;
        internal static ConfigEntry<float> AttackCooldown;
        internal static ConfigEntry<bool> ChainTransform;
        internal static ConfigEntry<int> FleeAfterHits;
        internal static ConfigEntry<float> FleeSpeed;
        internal static ConfigEntry<int> ItemHealth;
        internal static ConfigEntry<float> ItemHitForce;
        internal static ConfigEntry<float> DazeTime;
        internal static ConfigEntry<float> SlipFreeTime;
        internal static ConfigEntry<float> ItemHoldStrength;
        internal static ConfigEntry<bool> HealOnEscape;
        internal static ConfigEntry<float> BiteKnockdown;
        internal static ConfigEntry<float> ChargeStamina;
        internal static ConfigEntry<float> StaminaRecovery;
        internal static ConfigEntry<float> TrustTime;
        // Voice
        internal static ConfigEntry<float> SpeakIntervalMin;
        internal static ConfigEntry<float> SpeakIntervalMax;
        internal static ConfigEntry<float> SpeakRadius;
        internal static ConfigEntry<float> VoiceVolume;
        internal static ConfigEntry<bool> ShareMyVoice;
        internal static ConfigEntry<float> VoiceThreshold;
        internal static ConfigEntry<float> PauseToEndClip;
        internal static ConfigEntry<int> MaxStoredClips;
        // Testing
        internal static ConfigEntry<bool> OnlyMimic;
        internal static ConfigEntry<bool> SpawnInStartRoom;
        internal static ConfigEntry<bool> Harmless;
        internal static ConfigEntry<bool> StartSkinned;
        internal static ConfigEntry<bool> TransformWithoutKill;

        private void Awake()
        {
            Log = Logger;
            BindConfig();

            VoiceRecorder.RefreshSettings();
            VoiceThreshold.SettingChanged += (_, __) => VoiceRecorder.RefreshSettings();
            MaxStoredClips.SettingChanged += (_, __) => VoiceRecorder.RefreshSettings();
            PauseToEndClip.SettingChanged += (_, __) => VoiceRecorder.RefreshSettings();

            VoiceBank.RegisterEvents();
            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            MimicSession.Create(Config);

            string path = Path.Combine(Path.GetDirectoryName(Info.Location), BundleFile);
            if (!File.Exists(path)) { Log.LogError($"{BundleFile} is missing next to the DLL; the mimic can't spawn."); return; }
            BundleLoader.LoadBundle(path, bundle =>
            {
                var content = bundle.LoadAsset<EnemyContent>(ContentName);
                if (!content) { Log.LogError($"{BundleFile} has no \"{ContentName}\"."); return; }
                // A component whose script didn't resolve loads as null: say so instead of failing later.
                var prefab = bundle.LoadAsset<GameObject>(PrefabName);
                int missing = 0;
                if (prefab) foreach (var c in prefab.GetComponentsInChildren<Component>(true)) if (!c) missing++;
                if (!prefab || missing > 0) { Log.LogError($"The mimic prefab is broken ({missing} missing scripts); it won't spawn."); return; }
                Enemies.RegisterEnemy(content);
                Setup = content.Setup;
                Log.LogInfo("Mimic enemy registered.");
            });
            Log.LogInfo($"{Name} {Version} loaded.");
        }

        private void BindConfig()
        {
            OnlyMimic = Config.Bind("Testing", "OnlyMimic", false,
                "No other enemies, and a mimic always spawns. Host setting, takes effect from the next level.");
            Harmless = Config.Bind("Testing", "Harmless", false,
                "The mimic deals no damage (it still lunges, and flees after a disguised 'miss'). Host setting, hot-reloads.");
            StartSkinned = Config.Bind("Testing", "StartSkinned", false,
                "The mimic starts out already wearing a random living player's form (you, when solo). Host setting, takes effect from the next level.");
            TransformWithoutKill = Config.Bind("Testing", "TransformWithoutKill", false,
                "When the disguised mimic strikes, it takes the grabbing player's form without hurting them (whether the bite lands or not). Host setting, hot-reloads.");
            SpawnInStartRoom = Config.Bind("Testing", "SpawnInStartRoom", false,
                "Hide the mimic in the starting room (next to the truck) when possible. Host setting, takes effect from the next level.");

            SpawnChance = Config.Bind("Spawning", "SpawnChance", 0.5f,
                new ConfigDescription("Chance (0-1) that a mimic spawns in a level, in addition to the normal enemies. Host setting.",
                    new AcceptableValueRange<float>(0f, 1f)));

            DisguiseDamage = Config.Bind("Behaviour", "DisguiseDamage", 35,
                "Damage of the bite while disguised as an item (players have 100 health). Only a bite that kills lets it take the victim's form.");
            RelocateAfterMiss = Config.Bind("Behaviour", "RelocateAfterMiss", true,
                "If the bite doesn't kill, the mimic flees and hides as a different item at another spot.");
            RelocateMinDistance = Config.Bind("Behaviour", "RelocateMinDistance", 15f,
                "When fleeing, the new hiding spot is at least this far from every living player (if such a spot exists).");
            ShakeTime = Config.Bind("Behaviour", "ShakeTime", 0.7f,
                "The disguised mimic only attacks when grabbed: it shakes this many seconds in the player's hands, then bites.");
            BodyStrength = Config.Bind("Behaviour", "BodyStrength", 2.3f,
                "Combined grab strength needed to overpower the player form (a base player is 1.0, each strength upgrade +0.2; 2.3 = two players with two upgrades between them). Below this it can't be held.");
            MoveSpeed = Config.Bind("Behaviour", "MoveSpeed", 2.6f, "Walking speed while wearing a player's skin.");
            DetectionRadius = Config.Bind("Behaviour", "DetectionRadius", 22f, "How far away it notices players to follow.");
            FollowDistance = Config.Bind("Behaviour", "FollowDistance", 2f, "Distance it keeps from the player it is stalking (acts like a teammate).");
            AttackRange = Config.Bind("Behaviour", "AttackRange", 2.2f, "Distance at which it attacks an isolated player.");
            IsolationRadius = Config.Bind("Behaviour", "IsolationRadius", 8f, "A player only gets attacked if no other living player is within this radius.");
            AttackCooldown = Config.Bind("Behaviour", "AttackCooldown", 25f, "Seconds between attacks.");
            ChainTransform = Config.Bind("Behaviour", "ChainTransform", true, "Take the form of every new victim (otherwise keeps its first form).");
            FleeAfterHits = Config.Bind("Behaviour", "FleeAfterHits", 2,
                "Once found out: after this many hits the player form runs away and, when nobody can see it, hides as an item again. 0 = never flees.");
            ChargeStamina = Config.Bind("Behaviour", "ChargeStamina", 2f,
                "Seconds it can run at a target before it is out of breath and has to walk.");
            StaminaRecovery = Config.Bind("Behaviour", "StaminaRecovery", 8f,
                "Seconds to get its breath back from empty to full. It can run again at 60%.");
            TrustTime = Config.Bind("Behaviour", "TrustTime", 8f,
                "Seconds it plays teammate (following with its target in sight) before it may run at or attack them.");
            FleeSpeed = Config.Bind("Behaviour", "FleeSpeed", 5.5f, "Running speed of the player form while fleeing.");

            ItemHealth = Config.Bind("Item form", "ItemHealth", 5,
                "Hard hits (slams, throws, weapons) that kill the mimic in item form, whatever it is disguised as. It never breaks like a normal valuable. Host setting, hot-reloads.");
            ItemHitForce = Config.Bind("Item form", "ItemHitForce", 5f,
                "How sudden a knock must be to count as a hit: change of speed in m/s within one physics step. Lower = easier. Host setting, hot-reloads.");
            DazeTime = Config.Bind("Item form", "DazeTime", 1.5f,
                "Seconds it lies dazed after its bite misses: it can't move or wriggle free. 0 = runs at once. Host setting, hot-reloads.");
            SlipFreeTime = Config.Bind("Item form", "SlipFreeTime", 1.75f,
                "While running, it wriggles out of the hands of anyone holding it with too little strength after this many seconds. Host setting, hot-reloads.");
            ItemHoldStrength = Config.Bind("Item form", "ItemHoldStrength", 2f,
                "Combined grab strength that pins it down so it can't wriggle free (a base player is 1.0, each strength upgrade +0.2; 2.0 = two players). Host setting, hot-reloads.");
            BiteKnockdown = Config.Bind("Item form", "BiteKnockdown", 2.5f,
                "Seconds a landed bite knocks its victim prone (also with Harmless on). 0 = no knockdown. Host setting, hot-reloads.");
            HealOnEscape = Config.Bind("Item form", "HealOnEscape", true,
                "If it gets away and hides as something else, its hits are healed. Host setting, hot-reloads.");

            SpeakIntervalMin = Config.Bind("Voice", "SpeakIntervalMin", 5f, "Minimum seconds between voice lines.");
            SpeakIntervalMax = Config.Bind("Voice", "SpeakIntervalMax", 17f, "Maximum seconds between voice lines.");
            SpeakRadius = Config.Bind("Voice", "SpeakRadius", 20f, "Only speaks when a living player is within this distance.");
            VoiceVolume = Config.Bind("Voice", "VoiceVolume", 1f, "Local playback volume of mimicked voices.");
            ShareMyVoice = Config.Bind("Voice", "ShareMyVoice", true,
                "If you are killed by a mimic, send short clips of your own voice chat to the other players so it can imitate you. Clips are only kept in memory.");
            VoiceThreshold = Config.Bind("Voice", "VoiceThreshold", 0.015f, "RMS level that counts as speech when recording your own voice clips.");
            PauseToEndClip = Config.Bind("Voice", "PauseToEndClip", 0.9f,
                "Seconds of silence that end a recorded clip. Higher keeps whole sentences together; lower makes shorter clips.");
            MaxStoredClips = Config.Bind("Voice", "MaxStoredClips", 16, "How many of your own voice clips to keep in memory.");
        }
    }
}
