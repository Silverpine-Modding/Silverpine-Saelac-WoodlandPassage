using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace WoodlandPassage;

[HarmonyPatch]
internal static class Movement
{
    // A route can visit thousands of tiles. Resolve each collider's prefab once,
    // but read the setting live. Pooled colliders keep their prefab identity.
    private static readonly ConditionalWeakTable<TurfCollider, Obstacle> obstacles = new();

    private sealed class Obstacle
    {
        internal readonly ConfigEntry<bool> Setting;
        internal Obstacle(TurfCollider collider)
        {
            string prefab = SerializationManager.GetPrefabName(collider.gameObject);
            Setting = prefab switch
            {
                "prefab_nature_wood" or "prefab_nature_felledtree" => Plugin.GroundWood,
                "prefab_boulder_small" => Plugin.SmallRocks,
                "prefab_boulder_medium" => Plugin.MediumRocks,
                _ when IsSmallTree(prefab) => Plugin.SmallTrees,
                _ => null
            };
        }
    }

    internal static bool IsSmallTree(string prefab) => prefab is
        "prefab_tree_oak" or "prefab_tree_pine" or "prefab_tree_swamp" or
        "prefab_tree_willow" or "prefab_tree_mushroom_glowing_blue";

    private static bool AllowsPassage(TurfCollider collider) =>
        obstacles.GetValue(collider, c => new Obstacle(c)).Setting?.Value == true;

    private static bool TryGetBlockers(Vector2Int position, out List<TurfCollider> blockers)
    {
        if (!TurfCollider.TryGetImpassableColliders(position, out blockers))
            return false;
        // The native query returns a fresh list. Other occupants keep their own collision.
        blockers.RemoveAll(AllowsPassage);
        return blockers.Count > 0;
    }

    private static bool HasBlocker(Vector2Int position)
    {
        if (!TurfCollider.TryGetImpassableCollider(position, out var first))
            return false;
        return !AllowsPassage(first) || TryGetBlockers(position, out _);
    }

    private static bool TryGetRouteBlockers(Vector2Int position, out List<TurfCollider> blockers) =>
        ActorRouteSearch.Active ? TryGetBlockers(position, out blockers) :
            TurfCollider.TryGetImpassableColliders(position, out blockers);

    // Some actors have a collider of their own. When validating their position
    // on a newly loaded map, that collider can share the traversable tile.
    private static bool NeedsRelocation(Vector2Int position, PathfindingEntity entity)
    {
        if (!TurfCollider.TryGetImpassableCollider(position, out _))
            return false;
        TurfCollider.TryGetImpassableColliders(position, out var blockers);
        if (!blockers.Exists(AllowsPassage))
            return true;
        foreach (var blocker in blockers)
            if (!AllowsPassage(blocker) && blocker.gameObject != entity.gameObject)
                return true;
        return false;
    }

    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(EntityMover), nameof(EntityMover.TryMove));
        yield return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(EntityMover), "DoubleCheckAndAnimate"));
        yield return AccessTools.Method(typeof(Pathfinding), "ProcessNeighbors");
        yield return AccessTools.Method(typeof(PathfindingEntity), "OnWorldTileChanged");
        yield return AccessTools.Method(typeof(PathfindingEntity), nameof(PathfindingEntity.TryGetPositionOrCompensated));
        yield return AccessTools.Method(typeof(PathfindingEntity), nameof(PathfindingEntity.TryFindFreeTurfAroundPosition));
        yield return AccessTools.Method(typeof(PathfindingEntity), nameof(PathfindingEntity.FindFreeTurfsAroundPosition));
        yield return AccessTools.Method(typeof(PathfindingEntity), nameof(PathfindingEntity.FindFreeTurfsAroundPosition3x3));
        yield return AccessTools.Method(typeof(PathfindingEntity), nameof(PathfindingEntity.SetTargetPosition));
        // SetTargetPosition also checks replacement tiles inside a ForRangeDo callback.
        yield return typeof(PathfindingEntity).GetNestedTypes(BindingFlags.NonPublic)
            .SelectMany(AccessTools.GetDeclaredMethods)
            .Single(method => method.Name.StartsWith("<SetTargetPosition>", StringComparison.Ordinal) &&
                method.ReturnType == typeof(void) && method.GetParameters().Length == 1 &&
                method.GetParameters()[0].ParameterType == typeof(Vector2Int));
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var nativeList = AccessTools.Method(typeof(TurfCollider), nameof(TurfCollider.TryGetImpassableColliders));
        var nativeSingle = AccessTools.Method(typeof(TurfCollider), nameof(TurfCollider.HasImpassableCollider));
        var listQuery = AccessTools.Method(typeof(Movement), original.DeclaringType == typeof(Pathfinding) ?
            nameof(TryGetRouteBlockers) : nameof(TryGetBlockers));
        bool checkRelocation = original.Name == "OnWorldTileChanged";
        var singleQuery = AccessTools.Method(typeof(Movement), checkRelocation ? nameof(NeedsRelocation) : nameof(HasBlocker));
        int replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(nativeList))
            {
                instruction.operand = listQuery;
                replaced++;
            }
            else if (instruction.Calls(nativeSingle))
            {
                if (checkRelocation)
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                instruction.operand = singleQuery;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced == 0)
            throw new InvalidOperationException($"No movement collision query found in {original}.");
    }
}

// Dungeon generation also calls FindPath. Scope the neighbor filter to searches
// requested by a moving entity, including direct searches outside PathfindingEntity.
[HarmonyPatch(typeof(Pathfinding), nameof(Pathfinding.FindPath))]
internal static class ActorRouteSearch
{
    [ThreadStatic] internal static bool Active;

    private static void Prefix(GameObject requester, out bool __state)
    {
        __state = Active;
        Active = requester && requester.TryGetComponent<EntityMover>(out _);
    }

    private static void Finalizer(bool __state) => Active = __state;
}
