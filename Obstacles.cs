using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace WoodlandPassage;

internal static class Obstacles
{
    // A pooled collider keeps its prefab identity. Cache the category, never its current setting.
    private static readonly ConditionalWeakTable<TurfCollider, Category> categories = new();
    private static readonly Category Tree = new(Plugin.SmallTrees);
    private static readonly Category Wood = new(Plugin.GroundWood);
    private static readonly Category SmallRock = new(Plugin.SmallRocks);
    private static readonly Category MediumRock = new(Plugin.MediumRocks);
    private static readonly Category Other = new(null);

    private sealed class Category
    {
        internal readonly ConfigEntry<bool> Setting;
        internal Category(ConfigEntry<bool> setting) => Setting = setting;
    }

    private static Category Identify(TurfCollider collider)
    {
        // Same delimiters as SerializationManager.GetPrefabName, without allocating split arrays.
        var name = collider.name.AsSpan();
        int end = name.IndexOfAny(' ', '(');
        if (end >= 0)
            name = name.Slice(0, end);

        return name switch
        {
            "prefab_tree_oak" or "prefab_tree_pine" or "prefab_tree_swamp" or
            "prefab_tree_willow" or "prefab_tree_mushroom_glowing_blue" => Tree,
            "prefab_nature_wood" or "prefab_nature_felledtree" => Wood,
            "prefab_boulder_small" => SmallRock,
            "prefab_boulder_medium" => MediumRock,
            _ => Other
        };
    }

    private static Category GetCategory(TurfCollider collider) => categories.GetValue(collider, Identify);

    internal static bool IsSmallTree(TurfCollider collider) => GetCategory(collider) == Tree;

    // The game keeps this index for the process lifetime. Only read it directly when
    // the native query is unmodified. Its LINQ implementation creates a list per tile.
    private static readonly Dictionary<Vector2Int, List<TurfCollider>> index = GetNativeIndex();

    private static Dictionary<Vector2Int, List<TurfCollider>> GetNativeIndex()
    {
        var query = AccessTools.Method(typeof(TurfCollider), nameof(TurfCollider.TryGetImpassableColliders));
        if (Harmony.GetPatchInfo(query)?.Owners.Count > 0)
            return null;
        var field = typeof(TurfCollider).GetField("turfColliders", BindingFlags.NonPublic | BindingFlags.Static);
        return field?.GetValue(null) as Dictionary<Vector2Int, List<TurfCollider>>;
    }

    private static bool TryGetOccupants(Vector2Int position, out List<TurfCollider> occupants) =>
        index != null ? index.TryGetValue(position, out occupants) :
            TurfCollider.TryGetImpassableColliders(position, out occupants);

    private static bool Blocks(TurfCollider collider) =>
        !collider.passable && GetCategory(collider).Setting?.Value != true;

    internal static bool TryGetBlockers(Vector2Int position, out List<TurfCollider> blockers)
    {
        // All patched callers use the list only on success. Keep it private to the
        // caller because other movement patches can further filter it in place.
        blockers = null;
        if (!TryGetOccupants(position, out var occupants))
            return false;
        foreach (var collider in occupants)
        {
            if (!Blocks(collider))
                continue;
            blockers ??= new List<TurfCollider>(occupants.Count);
            blockers.Add(collider);
        }
        return blockers != null;
    }

    internal static bool HasBlocker(Vector2Int position)
    {
        if (!TryGetOccupants(position, out var occupants))
            return false;
        foreach (var collider in occupants)
            if (Blocks(collider))
                return true;
        return false;
    }

    internal static bool HasDisabledObstacle(Vector2Int position, bool flying)
    {
        if (!TryGetOccupants(position, out var occupants))
            return false;
        foreach (var collider in occupants)
            if (!collider.passable && !(flying && collider.abyss) && GetCategory(collider).Setting?.Value == false)
                return true;
        return false;
    }

    internal static bool NeedsRelocation(Vector2Int position, PathfindingEntity entity)
    {
        if (!TryGetOccupants(position, out var occupants))
            return false;
        foreach (var collider in occupants)
            if (Blocks(collider) && collider.gameObject != entity.gameObject)
                return true;
        return false;
    }

    internal static bool HasTree(Vector2Int position)
    {
        if (!TryGetOccupants(position, out var occupants))
            return false;
        foreach (var collider in occupants)
            if (IsSmallTree(collider))
                return true;
        return false;
    }
}
