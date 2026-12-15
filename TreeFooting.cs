using System;
using HarmonyLib;
using UnityEngine;

namespace WoodlandPassage;

[HarmonyPatch]
internal static class TreeFooting
{
    private static TurfCollider playerLeavingTree;
    private static Vector2Int protectedTile;
    private static bool landing;

    internal static void OnSettingChanged(object sender, EventArgs args) => ProtectCurrentTile();

    [HarmonyPostfix, HarmonyPatch(typeof(SerializationManager), nameof(SerializationManager.Load))]
    private static void ProtectCurrentTile()
    {
        playerLeavingTree = null;
        var player = Player.Instance;
        if (Plugin.SmallTrees.Value || !player || !player.entityMover || player.entityMover.Flying)
            return;

        // Turning passage off while standing in a tree must leave time to walk out.
        protectedTile = player.transform.GetVector2IntPosition();
        landing = player.entityMover.moving;
        if (landing || Obstacles.HasTree(protectedTile))
            playerLeavingTree = player.turfCollider;
    }

    // Queued movement unregisters the player even if another actor blocks the step.
    [HarmonyPostfix, HarmonyPatch(typeof(TurfCollider), nameof(TurfCollider.OnTurfRegistration))]
    private static void OnRegistered(TurfCollider __instance)
    {
        if (!ReferenceEquals(__instance, playerLeavingTree))
            return;
        var tile = __instance.transform.GetVector2IntPosition();
        if (landing)
        {
            // The animation may already have passed the final collision check.
            landing = false;
            protectedTile = tile;
            if (!Obstacles.HasTree(tile))
                playerLeavingTree = null;
        }
        else if (tile != protectedTile)
            playerLeavingTree = null;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(TurfCollider), nameof(TurfCollider.OnStayedOn))]
    private static bool CheckFooting(TurfCollider __instance, GameObject caller)
    {
        // Silverpine uses the abyss flag for both flying over trees and falling when stationary.
        if (!__instance.abyss)
            return true;
        if (Plugin.SmallTrees.Value)
            return !Obstacles.IsSmallTree(__instance);
        return !playerLeavingTree || caller != playerLeavingTree.gameObject ||
               !Obstacles.IsSmallTree(__instance) || __instance.transform.GetVector2IntPosition() != protectedTile;
    }
}
