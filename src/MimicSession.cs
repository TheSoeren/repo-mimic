using BepInEx.Configuration;
using REPOLib.Modules;
using UnityEngine;

namespace Mimic
{
    /// <summary>
    /// Lives for the whole game session on every client: config hot reload, voice diagnostics, and
    /// per-level housekeeping (dropping last level's voices, asking for this level's on joining).
    /// On the host it also decides whether this level gets a mimic: an extra enemy on top of the
    /// normal ones, spawned through REPOLib (MimicEnemy takes over from there).
    /// </summary>
    internal class MimicSession : MonoBehaviour
    {
        internal static MimicSession Instance { get; private set; }

        private ConfigFile config;
        private System.DateTime configWriteTime;
        private float nextConfigCheck;
        private int levelId;
        private float voiceRequestAt = -1f;
        private bool spawnRolled;         // this level's spawn roll is done
        private int loggedClips;
        private float voiceReportAt;
        private bool memoryLogged;        // this level's memory line is written
        private int levelCount;

        internal static void Create(ConfigFile config)
        {
            var go = new GameObject("Mimic.Session") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<MimicSession>();
            Instance.config = config;
            Instance.configWriteTime = Instance.ReadWriteTime();
        }

        private void Update()
        {
            ConfigTick();
            VoiceDiagnostics();

            var gen = LevelGenerator.Instance;
            int id = gen ? gen.GetInstanceID() : 0;
            if (id != levelId)
            {
                levelId = id;
                VoiceBank.Clear();
                voiceRequestAt = Time.time + 3f;
                spawnRolled = false;
                memoryLogged = false;
            }
            if (!memoryLogged && gen && gen.Generated) { memoryLogged = true; LogMemory(); }
            SpawnTick(gen);
            // Someone who joins mid-level asks the earlier victims for their voices.
            if (voiceRequestAt >= 0f && Time.time >= voiceRequestAt && gen && gen.Generated)
            {
                voiceRequestAt = -1f;
                if (!SemiFunc.IsMasterClientOrSingleplayer()) VoiceBank.RequestAll();
            }
        }

        // ---- the extra monster (host) -------------------------------------------------------------

        private void SpawnTick(LevelGenerator gen)
        {
            if (spawnRolled || !SemiFunc.IsMasterClientOrSingleplayer()) return;
            bool inLevel = gen && gen.Generated && SemiFunc.RunIsLevel() && !SemiFunc.RunIsShop() && !SemiFunc.RunIsArena();
            if (!inLevel || !Plugin.Setup) return;

            spawnRolled = true;
            if (!Plugin.OnlyMimic.Value && Random.value >= Plugin.SpawnChance.Value)
            {
                Plugin.Log.LogInfo($"No mimic in this level (SpawnChance {Plugin.SpawnChance.Value:0.##}).");
                return;
            }
            Plugin.Log.LogInfo("A mimic will hide in this level.");

            // Anywhere on the navmesh: it starts despawned and hides itself as an item (MimicEnemy.Begin).
            var at = Spots.FindSpot(false, false);
            if (at == null) { Plugin.Log.LogWarning("Mimic: no spot on the navmesh to spawn it."); return; }
            var spawned = Enemies.SpawnEnemy(Plugin.Setup, at.Value, Quaternion.identity, spawnDespawned: true);
            if (spawned == null || spawned.Count == 0) Plugin.Log.LogWarning("Mimic: REPOLib couldn't spawn it.");
        }

        // ---- memory: one line per level, to tell a leak in the mod from the game's own growth ----------

        private void LogMemory()
        {
            const double MB = 1024.0 * 1024.0;
            long process = 0;
            try { using (var p = System.Diagnostics.Process.GetCurrentProcess()) process = p.WorkingSet64; }
            catch { /* not available on every runtime */ }
            var (clips, samples) = VoiceBank.Stats();
            Plugin.Log.LogInfo(
                $"Memory, level {++levelCount} ({Time.realtimeSinceStartup / 60f:0} min in): " +
                $"process {process / MB:0} MB, " +
                $"Unity allocated {UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / MB:0} / reserved {UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong() / MB:0} MB, " +
                $"graphics {UnityEngine.Profiling.Profiler.GetAllocatedMemoryForGraphicsDriver() / MB:0} MB, " +
                $"managed {UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() / MB:0} / heap {UnityEngine.Profiling.Profiler.GetMonoHeapSizeLong() / MB:0} MB, " +
                $"mimic voices {clips} clip(s) {samples * 4 / MB:0.0} MB, mimic skins alive {Object.FindObjectsByType<MimicSkin>(FindObjectsSortMode.None).Length}.");
        }

        // ---- config hot reload ---------------------------------------------------------------
        // Polls the file's modification time: FileSystemWatcher is unreliable under Mono/Proton.

        private System.DateTime ReadWriteTime()
        {
            try { return System.IO.File.GetLastWriteTimeUtc(config.ConfigFilePath); }
            catch { return default; }
        }

        private void ConfigTick()
        {
            if (config == null || Time.unscaledTime < nextConfigCheck) return;
            nextConfigCheck = Time.unscaledTime + 1f;
            var t = ReadWriteTime();
            if (t == configWriteTime) return;
            configWriteTime = t;
            try
            {
                config.Reload();
                VoiceRecorder.RefreshSettings();
                Plugin.Log.LogInfo("Config reloaded.");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Config reload failed (file mid-save?): {e.Message}");
                configWriteTime = default; // retry next check
            }
        }

        private void VoiceDiagnostics()
        {
            int n = VoiceRecorder.RecordedCount;
            if (n != loggedClips)
            {
                loggedClips = n;
                Plugin.Log.LogInfo($"Recorded voice clip #{n} ({VoiceRecorder.LastClipSeconds:0.0} s).");
            }
            if (Time.unscaledTime >= voiceReportAt)
            {
                voiceReportAt = Time.unscaledTime + 60f;
                Plugin.Log.LogInfo($"Voice: {VoiceRecorder.FrameCount} mic frames ({VoiceRecorder.ActiveFrameCount} active), {n} clips recorded, noise {VoiceRecorder.NoiseFloor:0.0000}, peak {VoiceRecorder.PeakRms:0.0000}, open segment {VoiceRecorder.OpenSegmentSeconds:0.0} s.");
                VoiceRecorder.PeakRms = 0f;
            }
        }
    }
}
