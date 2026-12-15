using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace WoodlandPassage;

[HarmonyPatch]
internal static class ActiveRoutes
{
    private readonly struct Request
    {
        internal readonly Vector2Int Destination;
        internal readonly Vector2Int Resolved;
        internal readonly Predicate<Vector2Int> Rule;
        internal readonly Queue<Direction> Path;

        internal Request(Vector2Int destination, Vector2Int resolved, Predicate<Vector2Int> rule, Queue<Direction> path)
        {
            Destination = destination;
            Resolved = resolved;
            Rule = rule;
            Path = path;
        }
    }

    private static readonly Dictionary<PathfindingEntity, Request> requests = new();
    private enum Update { CheckSavedPath, Rebuild }
    private static readonly Dictionary<PathfindingEntity, Update> pending = new();

    // The game may replace a blocked destination with a nearby tile, or reject
    // the request entirely. Only an accepted request replaces the path queue.
    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.SetTargetPosition))]
    private static void Capture(Vector2Int targetPosition, Queue<Direction> ___path,
        out (Vector2Int Destination, Queue<Direction> PreviousPath) __state)
        => __state = (targetPosition, ___path);

    [HarmonyPostfix, HarmonyPriority(Priority.First)]
    [HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.SetTargetPosition))]
    private static void Remember(PathfindingEntity __instance, Predicate<Vector2Int> specialPathfindingRule,
        Queue<Direction> ___path, bool __runOriginal, (Vector2Int Destination, Queue<Direction> PreviousPath) __state)
    {
        if (__runOriginal && ___path != __state.PreviousPath)
        {
            requests[__instance] = new Request(__state.Destination, __instance.GetTargetPosition(), specialPathfindingRule, ___path);
            pending.Remove(__instance);
        }
        else if (!__runOriginal && requests.TryGetValue(__instance, out var previous) && previous.Path != ___path)
        {
            // Another planner took ownership without calling the native method.
            Forget(__instance);
        }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.ClearPathAndDeclareSuccess))]
    private static void BeforeArrival(PathfindingEntity __instance) => Forget(__instance);

    [HarmonyPrefix, HarmonyPatch(typeof(PathfindingEntity), "OnDestroy")]
    private static void OnDestroyed(PathfindingEntity __instance) => Forget(__instance);

    private static void Forget(PathfindingEntity entity)
    {
        requests.Remove(entity);
        pending.Remove(entity);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.Deserialize))]
    private static void Restore(PathfindingEntity __instance, Queue<Direction> ___path)
    {
        if (__instance.HasReachedTargetPosition)
            Forget(__instance);
        else
        {
            var target = __instance.GetTargetPosition();
            requests[__instance] = new Request(target, target, null, ___path);
            // Other saved objects may not have registered their colliders yet.
            pending[__instance] = Update.CheckSavedPath;
        }
    }

    private static bool NeedsDetour(Vector2Int position, Queue<Direction> path, bool flying)
    {
        foreach (var direction in path)
        {
            position = position.GetDirectionPosition(direction);
            if (Obstacles.HasDisabledObstacle(position, flying))
                return true;
        }
        return false;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(PathfindingEntity), "OnPreProcessTurn")]
    private static void BeforeTurn(PathfindingEntity __instance, Queue<Direction> ___path, EntityMover ___entityMover)
    {
        if (pending.Count == 0 || !pending.Remove(__instance, out var update) || __instance.HasReachedTargetPosition)
            return;
        if (update == Update.Rebuild || NeedsDetour(__instance.transform.GetVector2IntPosition(), ___path, ___entityMover.Flying))
            Replan(__instance, __instance.GetTargetPosition(), null);
    }

    // Native recalculation supplies only the resolved tile. Keep a scripted
    // movement rule and the original request while that same route is active.
    [HarmonyTranspiler, HarmonyPatch(typeof(PathfindingEntity), nameof(PathfindingEntity.RecalculatePath))]
    private static IEnumerable<CodeInstruction> PreserveRequest(IEnumerable<CodeInstruction> instructions) =>
        Transpilers.MethodReplacer(instructions,
            AccessTools.Method(typeof(PathfindingEntity), nameof(PathfindingEntity.SetTargetPosition)),
            AccessTools.Method(typeof(ActiveRoutes), nameof(Replan)));

    private static void Replan(PathfindingEntity entity, Vector2Int target, Predicate<Vector2Int> rule)
    {
        if (requests.TryGetValue(entity, out var request) && request.Resolved == target)
        {
            using var segment = VerticalLayers.ResumeSegment(entity);
            entity.SetTargetPosition(request.Destination, request.Rule);
        }
        else
            entity.SetTargetPosition(target, rule);
    }

    // Vertical Layers treats an unguarded same-floor request as a cancellation
    // of the whole trip. Use its existing scope when refreshing a stair segment.
    private static class VerticalLayers
    {
        private static readonly Type navigator;
        private static readonly Func<IDisposable> enter;

        static VerticalLayers()
        {
            if (!Chainloader.PluginInfos.TryGetValue("renegadex.silverpine.verticallayers", out var plugin))
                return;
            var assembly = plugin.Instance?.GetType().Assembly;
            navigator = assembly?.GetType("SilverpineVerticalLayers.CrossLayerNavigator");
            var method = assembly?.GetType("SilverpineVerticalLayers.CrossLayerRoutingGuard")?
                .GetMethod("Enter", BindingFlags.Static | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (navigator != null && method?.ReturnType == typeof(IDisposable))
                enter = (Func<IDisposable>)method.CreateDelegate(typeof(Func<IDisposable>));
        }

        internal static IDisposable ResumeSegment(PathfindingEntity entity) =>
            enter != null && entity.TryGetComponent(navigator, out _) ? enter() : null;
    }

    internal static void Refresh(object sender, EventArgs args)
    {
        bool opening = ((ConfigEntry<bool>)sender).Value;
        // TryPath dequeues a step before the queued animation begins.
        bool midTurn = ActionQueue.Instance && ActionQueue.Instance.turnBeingProcessed;
        // SetTargetPosition can update this dictionary, including through other mods.
        foreach (var entity in requests.Keys.ToArray())
        {
            if (!entity || entity.HasReachedTargetPosition)
            {
                Forget(entity);
                continue;
            }
            if (!requests.TryGetValue(entity, out var request))
                continue;
            var mover = entity.GetComponent<EntityMover>();
            if (midTurn || !entity.isActiveAndEnabled || mover.moving)
            {
                pending[entity] = Update.Rebuild;
                continue;
            }

            var start = entity.transform.GetVector2IntPosition();
            var target = entity.GetTargetPosition();
            if (target == request.Resolved && !pending.ContainsKey(entity))
            {
                // Closing a passage only affects paths that use it. Opening one
                // cannot shorten a direct path to the originally requested tile.
                if (!opening && !NeedsDetour(start, request.Path, mover.Flying))
                    continue;
                if (opening && !entity.gotStuck && target == request.Destination &&
                    request.Path.Count == Mathf.Abs(start.x - target.x) + Mathf.Abs(start.y - target.y))
                    continue;
            }
            Replan(entity, target, null);
        }
    }
}
