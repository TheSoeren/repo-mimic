using HarmonyLib;

namespace Mimic
{
    /// <summary>
    /// The mimic is an extra monster, rolled once per level (MimicSession), never one of the level's
    /// normal enemies: keep the game's enemy picker from choosing it.
    /// </summary>
    [HarmonyPatch(typeof(EnemyDirector), "PickEnemies")]
    internal static class NotPickedPatch
    {
        private static void Prefix(System.Collections.Generic.List<EnemySetup> _enemiesList)
        {
            if (Plugin.Setup) _enemiesList.RemoveAll(e => e == Plugin.Setup);
        }
    }

    /// <summary>Testing: no normal enemies (the mimic then always spawns, see MimicSession).</summary>
    [HarmonyPatch(typeof(EnemyDirector), nameof(EnemyDirector.AmountSetup))]
    internal static class OnlyMimicPatch
    {
        // LevelGenerator spawns totalAmount enemies right after AmountSetup.
        private static void Postfix(EnemyDirector __instance)
        {
            if (!Plugin.OnlyMimic.Value || !SemiFunc.IsMasterClientOrSingleplayer()) return;
            __instance.totalAmount = 0;
            Plugin.Log.LogInfo("OnlyMimic: no other enemies in this level.");
        }
    }

    /// <summary>
    /// Grabbing an enemy shows its name in red (EnemyRigidbody.Update -> ItemInfoUI). For the mimic
    /// that would give the disguise away: show nothing instead.
    /// </summary>
    [HarmonyPatch(typeof(ItemInfoUI), nameof(ItemInfoUI.ItemInfoText))]
    internal static class HideNamePatch
    {
        private static bool Prefix(bool enemy)
        {
            if (!enemy) return true;
            var grabbed = PhysGrabber.instance ? PhysGrabber.instance.grabbedPhysGrabObject : null;
            return !grabbed || !grabbed.GetComponentInParent<MimicEnemy>();
        }
    }
}
