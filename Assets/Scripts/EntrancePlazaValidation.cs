#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

internal static class EntrancePlazaValidation
{
    [MenuItem("等距联机/验证主城入口广场")]
    public static void Run()
    {
        var root = new GameObject("入口通行验证");
        try
        {
            CapitalScenery.AddColliders(root, null);
            Physics2D.SyncTransforms();
            var walls = root.GetComponents<Collider2D>();
            var entrances = CapitalLayout.Entrances;
            if (entrances.Length != 5) throw new Exception("Expected five entrance plazas");
            for (int i = 0; i < entrances.Length; i++)
            {
                Vector2 center = entrances[i].Center;
                Vector2 road = Mathf.Abs(center.x) > Mathf.Abs(center.y) ? new(center.x, 0f) : new(0f, center.y);
                if (CapitalLayout.InsideEntrance(i, Vector2.MoveTowards(road, center, 3.3f)) ||
                    !CapitalLayout.InsideEntrance(i, center)) throw new Exception($"Incorrect road boundary: {i}");
                for (int j = 0; j < i; j++)
                    if (Vector2.Distance(center, entrances[j].Center) < 2f * CapitalLayout.EntranceRadius)
                        throw new Exception($"Overlapping plazas: {i}, {j}");
                foreach (Collider2D wall in walls)
                {
                    if (Vector2.Distance(wall.ClosestPoint(center), center) < CapitalLayout.EntranceRadius)
                        throw new Exception($"Obstacle on plaza {i}");
                    for (int step = 0; step <= 16; step++)
                    {
                        Vector2 p = Vector2.Lerp(road, center, step / 16f);
                        if (Vector2.Distance(wall.ClosestPoint(p), p) < ArenaMap.PlayerRadius)
                            throw new Exception($"Blocked approach to plaza {i}");
                    }
                }
            }
            for (int index = 0; index < MatchArena.RaidCapacity; index++)
            {
                Vector2 landing = CapitalLayout.RaidReturn(index);
                if (CapitalLayout.InsideEntrance(CapitalLayout.RaidEntrance, landing))
                    throw new Exception($"Raid return restarts gathering: {index}");
                foreach (Collider2D wall in walls)
                    if (Vector2.Distance(wall.ClosestPoint(landing), landing) < ArenaMap.PlayerRadius)
                        throw new Exception($"Raid return obstructed: {index}");
            }
            Debug.Log("Five roadside entrance plazas and the raid return points verified.");
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }
}
#endif
