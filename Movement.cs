using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace WoodlandPassage;

[HarmonyPatch]
internal static class Movement
{
    private static bool TryGetRouteBlockers(Vector2Int position, out List<TurfCollider> blockers) =>
        ActorRouteSearch.Active ? Obstacles.TryGetBlockers(position, out blockers) :
            TurfCollider.TryGetImpassableColliders(position, out blockers);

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
        yield return AccessTools.Method(typeof(RoutineArgument_RandomPath), nameof(RoutineArgument_RandomPath.OnPostProcessTurn));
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
        var listQuery = original.DeclaringType == typeof(Pathfinding)
            ? AccessTools.Method(typeof(Movement), nameof(TryGetRouteBlockers))
            : AccessTools.Method(typeof(Obstacles), nameof(Obstacles.TryGetBlockers));
        bool checkRelocation = original.Name == "OnWorldTileChanged";
        var singleQuery = AccessTools.Method(typeof(Obstacles), checkRelocation ?
            nameof(Obstacles.NeedsRelocation) : nameof(Obstacles.HasBlocker));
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
