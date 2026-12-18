using System.Collections;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Realtime;
using REPOLib.Modules;
using UnityEngine;

namespace Mimic
{
    /// <summary>
    /// Voice clips of mimicked players, keyed by the victim's PlayerAvatar view ID.
    /// Filled by the victim's own client streaming its recordings after it was killed.
    /// </summary>
    internal static class VoiceBank
    {
        private const int ChunkBytes = 8000;
        private const float ChunkInterval = 0.08f;

        private static NetworkedEvent clipEvent;    // [int victimViewID, int clip, int chunk, int totalChunks, byte[] data]
        private static NetworkedEvent requestEvent; // [] a player who joined mid-level asks for the clips shared so far

        private class Pending
        {
            public byte[][] chunks;
            public int received;
        }

        private static readonly Dictionary<int, List<AudioClip>> Clips = new Dictionary<int, List<AudioClip>>();
        private static readonly Dictionary<(int view, int clip), Pending> Incoming = new Dictionary<(int, int), Pending>();
        private static readonly HashSet<int> UploadedAs = new HashSet<int>();
        private static readonly Dictionary<int, int> LastPicked = new Dictionary<int, int>();
        private static readonly HashSet<float[]> LocalAdded = new HashSet<float[]>();

        /// <summary>Event codes are handed out in registration order: every client registers the same ones at start-up.</summary>
        internal static void RegisterEvents()
        {
            clipEvent = new NetworkedEvent("Mimic Voice Clip", OnClip);
            requestEvent = new NetworkedEvent("Mimic Voice Request", OnRequest);
        }

        public static void Clear()
        {
            foreach (var list in Clips.Values)
                foreach (var c in list) if (c) Object.Destroy(c);
            Clips.Clear();
            Incoming.Clear();
            UploadedAs.Clear();
            LocalAdded.Clear();
            LastPicked.Clear();
        }

        /// <summary>For the memory log: clips held and their total length in samples.</summary>
        public static (int clips, long samples) Stats()
        {
            int n = 0; long samples = 0;
            foreach (var list in Clips.Values)
                foreach (var c in list) if (c) { n++; samples += c.samples; }
            return (n, samples);
        }

        public static AudioClip Pick(int victimView, int seed)
        {
            if (!Clips.TryGetValue(victimView, out var list) || list.Count == 0) return null;
            int i = (seed & int.MaxValue) % list.Count;
            // never the same line twice in a row
            if (list.Count > 1 && LastPicked.TryGetValue(victimView, out var last) && i == last) i = (i + 1) % list.Count;
            LastPicked[victimView] = i;
            return list[i];
        }

        /// <summary>Adds any of the local player's recordings that aren't in the bank yet (no network).</summary>
        public static void SyncLocal(int localView)
        {
            foreach (var rec in VoiceRecorder.Snapshot())
                if (LocalAdded.Add(rec)) AddClip(localView, rec);
        }

        private static int Count(int victimView) => Clips.TryGetValue(victimView, out var l) ? l.Count : 0;

        /// <summary>Called on the victim's own machine: stream its recorded clips to everybody.</summary>
        public static void Share(int victimView)
        {
            if (MimicSession.Instance) MimicSession.Instance.StartCoroutine(Upload(victimView, -1));
        }

        internal static void RequestAll()
        {
            if (SemiFunc.IsMultiplayer()) requestEvent.RaiseEvent(new object[0], NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        private static void OnRequest(EventData e)
        {
            foreach (int view in UploadedAs)
                MimicSession.Instance.StartCoroutine(Upload(view, e.Sender));
        }

        /// <param name="toActor">-1: everyone (first share); otherwise only that player</param>
        private static IEnumerator Upload(int victimView, int toActor)
        {
            if (toActor < 0 && !UploadedAs.Add(victimView)) yield break;
            var recordings = VoiceRecorder.Snapshot();
            Plugin.Log.LogInfo(toActor < 0 ? $"Sharing {recordings.Count} voice clip(s) with the mimic."
                                           : $"Sending {recordings.Count} voice clip(s) to a player who joined.");
            var target = toActor < 0 ? NetworkingEvents.RaiseOthers : new RaiseEventOptions { TargetActors = new[] { toActor } };

            for (int c = 0; c < recordings.Count; c++)
            {
                if (LocalAdded.Add(recordings[c])) AddClip(victimView, recordings[c]); // local copy, no round-trip
                if (!SemiFunc.IsMultiplayer()) continue;

                byte[] encoded = MuLaw.Encode(recordings[c]);
                int total = (encoded.Length + ChunkBytes - 1) / ChunkBytes;
                for (int k = 0; k < total; k++)
                {
                    int len = Mathf.Min(ChunkBytes, encoded.Length - k * ChunkBytes);
                    var part = new byte[len];
                    System.Buffer.BlockCopy(encoded, k * ChunkBytes, part, 0, len);
                    clipEvent.RaiseEvent(new object[] { victimView, c, k, total, part }, target, SendOptions.SendReliable);
                    yield return new WaitForSeconds(ChunkInterval);
                }
            }
        }

        private static void OnClip(EventData e)
        {
            if (!(e.CustomData is object[] d) || d.Length < 5) return;
            int view = (int)d[0], clip = (int)d[1], chunk = (int)d[2], total = (int)d[3];
            var bytes = d[4] as byte[];
            if (bytes == null || total <= 0 || total > 64 || chunk < 0 || chunk >= total || clip < 0 || clip > 64) return;

            // Only the owner of that avatar may send clips for it.
            var pv = Photon.Pun.PhotonView.Find(view);
            if (!pv || pv.OwnerActorNr != e.Sender) return;

            var key = (view, clip);
            if (!Incoming.TryGetValue(key, out var p) || p.chunks.Length != total)
                Incoming[key] = p = new Pending { chunks = new byte[total][] };
            if (p.chunks[chunk] != null) return;
            p.chunks[chunk] = bytes;
            if (++p.received < total) return;

            Incoming.Remove(key);
            int size = 0;
            foreach (var b in p.chunks) size += b.Length;
            var all = new byte[size];
            int o = 0;
            foreach (var b in p.chunks) { System.Buffer.BlockCopy(b, 0, all, o, b.Length); o += b.Length; }
            AddClip(view, MuLaw.Decode(all));
        }

        private static void AddClip(int view, float[] pcm)
        {
            if (pcm.Length == 0) return;
            var clip = AudioClip.Create($"mimic_{view}_{Count(view)}", pcm.Length, 1, VoiceRecorder.StoreRate, false);
            clip.SetData(pcm, 0);
            if (!Clips.TryGetValue(view, out var list)) Clips[view] = list = new List<AudioClip>();
            list.Add(clip);
        }
    }
}
