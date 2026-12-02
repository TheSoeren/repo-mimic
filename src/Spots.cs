using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace Mimic
{
    /// <summary>Where the mimic can hide and walk: shared queries over the level (host side).</summary>
    internal static class Spots
    {
        internal static List<PlayerAvatar> Living() =>
            SemiFunc.PlayerGetList().Where(p => p && !p.isDisabled && !p.deadSet && p.playerHealth).ToList();

        internal static NavMeshQueryFilter Filter()
        {
            int agent = 0;
            var surface = LevelGenerator.Instance ? LevelGenerator.Instance.NavMeshSurface : null;
            if (surface) agent = surface.agentTypeID;
            return new NavMeshQueryFilter { agentTypeID = agent, areaMask = NavMesh.AllAreas };
        }

        internal static bool OnNav(Vector3 p, float range, out Vector3 hit)
        {
            if (NavMesh.SamplePosition(p, out var h, range, Filter())) { hit = h.position; return true; }
            hit = p;
            return false;
        }

        internal static bool SeenByAnyone(Vector3 pos) =>
            Living().Any(p => SemiFunc.PlayerVisionCheck(pos, 40f, p, false));

        /// <summary>A hiding spot. Away from players (and out of their sight) when fleeing.</summary>
        internal static Vector3? FindSpot(bool startRoom, bool awayFromPlayers)
        {
            var all = LevelGenerator.Instance ? LevelGenerator.Instance.LevelPathPoints.Where(p => p).ToList() : null;
            if (all == null || all.Count == 0) return null;

            if (startRoom)
            {
                var truck = all.Where(p => p.Truck).Select(p => p.transform.position).ToList();
                var start = all.Where(p => p.inStartRoom && !p.Truck)
                    .OrderByDescending(p => truck.Count == 0 ? 0f : truck.Min(t => Vector3.Distance(t, p.transform.position)))
                    .FirstOrDefault();
                if (start && OnNav(start.transform.position, 3f, out var s)) return s;
                Plugin.Log.LogWarning("SpawnInStartRoom: no usable start-room spot, spawning normally.");
            }

            var points = all.Where(p => !p.inStartRoom && !p.Truck).ToArray();
            if (points.Length == 0) points = all.ToArray();

            if (awayFromPlayers)
            {
                var players = Living().Select(p => p.transform.position).ToList();
                float Nearest(LevelPoint lp) => players.Count == 0 ? float.MaxValue : players.Min(pp => Vector3.Distance(pp, lp.transform.position));
                var far = points.Where(lp => Nearest(lp) >= Plugin.RelocateMinDistance.Value).ToArray();
                points = far.Length > 0 ? far : points.OrderByDescending(Nearest).Take(Mathf.Max(1, points.Length / 2)).ToArray();
            }

            for (int attempt = 0; attempt < 15; attempt++)
            {
                var p = points[Random.Range(0, points.Length)];
                if (!OnNav(p.transform.position + Random.insideUnitSphere * 1.5f, 3f, out var hit)) continue;
                if (awayFromPlayers && attempt < 10 && SeenByAnyone(hit + Vector3.up * 0.5f)) continue;
                return hit;
            }
            return null;
        }

        /// <summary>Where the item form hides: a free valuable volume (shelf, table, ...) when possible, else the floor.</summary>
        internal struct ItemSpot
        {
            public Vector3 pos;
            public Quaternion rot;
            public ValuableVolume.Type? size; // null: floor spot, any small valuable fits
        }

        internal static readonly ValuableVolume.Type[] ItemSizes = { ValuableVolume.Type.Tiny, ValuableVolume.Type.Small, ValuableVolume.Type.Medium };

        /// <summary>Is something grabbable (another valuable, an item, a player) already sitting there?</summary>
        internal static bool Occupied(Vector3 pos)
        {
            foreach (var c in Physics.OverlapSphere(pos + Vector3.up * 0.25f, 0.35f, ~0, QueryTriggerInteraction.Ignore))
                if (c.GetComponentInParent<PhysGrabObject>() || c.GetComponentInParent<PlayerAvatar>()) return true;
            return false;
        }

        internal static ItemSpot? FindItemSpot(bool startRoom, bool awayFromPlayers)
        {
            var volumes = Object.FindObjectsByType<ValuableVolume>(FindObjectsSortMode.None)
                .Where(v => v && ItemSizes.Contains(v.VolumeType) && v.Module && v.Module.StartRoom == startRoom)
                .ToList();
            if (startRoom && volumes.Count == 0) Plugin.Log.LogWarning("SpawnInStartRoom: no valuable spot in the start room, hiding on the floor.");

            if (awayFromPlayers && volumes.Count > 0)
            {
                var players = Living().Select(p => p.transform.position).ToList();
                float Nearest(ValuableVolume v) => players.Count == 0 ? float.MaxValue : players.Min(pp => Vector3.Distance(pp, v.transform.position));
                var far = volumes.Where(v => Nearest(v) >= Plugin.RelocateMinDistance.Value).ToList();
                volumes = far.Count > 0 ? far : volumes.OrderByDescending(Nearest).Take(Mathf.Max(1, volumes.Count / 2)).ToList();
            }

            for (int attempt = 0; attempt < 20 && volumes.Count > 0; attempt++)
            {
                var v = volumes[Random.Range(0, volumes.Count)];
                var pos = v.transform.position;
                if (Occupied(pos)) continue;
                if (awayFromPlayers && attempt < 14 && SeenByAnyone(pos + Vector3.up * 0.2f)) continue;
                return new ItemSpot { pos = pos, rot = v.transform.rotation, size = v.VolumeType };
            }

            var floor = FindSpot(startRoom, awayFromPlayers);
            if (floor == null) return null;
            return new ItemSpot { pos = floor.Value + Vector3.up * 0.5f, rot = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f), size = null };
        }
    }
}
