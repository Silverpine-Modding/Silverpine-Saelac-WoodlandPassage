using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace WoodlandPassage;

[HarmonyPatch]
internal static class ActiveRoutes
{
    private sealed class Request
    {
        internal Vector2Int Destination;
        internal Predicate<Vector2Int> Rule;
    }

    private static readonly ConditionalWeakTable<PathfindingEntity, Request> requests = new();

    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.SetTargetPosition))]
    private static void Remember(PathfindingEntity __instance, Vector2Int targetPosition, Predicate<Vector2Int> specialPathfindingRule)
    {
        var request = requests.GetValue(__instance, _ => new Request());
        request.Destination = targetPosition;
        request.Rule = specialPathfindingRule;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.Deserialize))]
    private static void ForgetPreviousRoute(PathfindingEntity __instance) => requests.Remove(__instance);

    internal static void Refresh(object sender, EventArgs args)
    {
        foreach (var entity in UnityEngine.Object.FindObjectsOfType<PathfindingEntity>())
        {
            if (entity.HasReachedTargetPosition)
                continue;
            if (requests.TryGetValue(entity, out var request))
                entity.SetTargetPosition(request.Destination, request.Rule);
            else
                entity.RecalculatePath();
        }
    }
}
