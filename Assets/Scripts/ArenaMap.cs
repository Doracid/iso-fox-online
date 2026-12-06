using System.Collections.Generic;
using UnityEngine;

internal static class ArenaMap
{
    internal const int Width = 48;
    internal const int Height = 38;
    internal const float PlayerRadius = .42f;
    internal const float MonsterRadius = .40f;
    internal static readonly Vector2 Center = new(350f, 350f);
    internal static readonly Vector2 Portal = CapitalLayout.Entrances[CapitalLayout.ArenaEntrance].Center;
    internal static readonly Vector2 RaidPortal = CapitalLayout.Entrances[CapitalLayout.RaidEntrance].Center;
    internal const float PortalNoticeRadius = 5f;
    internal static readonly Rect Field = new(Center - new Vector2(Width, Height) * .5f, new Vector2(Width, Height));
    internal static readonly Rect[] Buildings =
    {
        Square(-9, -7, 3), Square(-9, 7, 3), Square(9, -7, 3), Square(9, 7, 3),
        Square(0, 0, 4), Square(0, -9, 3), Square(0, 9, 3),
        Square(-15, -12, 3), Square(-15, 12, 3), Square(15, -12, 3), Square(15, 12, 3)
    };

    private static Rect Square(float x, float y, float size)
        => new(Center + new Vector2(x, y) - Vector2.one * (size * .5f), Vector2.one * size);

    internal static Vector2 Spawn(byte team, int index)
    {
        float x = Width * .5f - 4f - (index / 4) * 2f;
        return Center + new Vector2(team == 1 ? -x : x, (index % 4 - 1.5f) * 2.6f);
    }

    internal static bool CanStand(Vector2 point, float radius)
    {
        if (point.x < Field.xMin + radius || point.x > Field.xMax - radius
            || point.y < Field.yMin + radius || point.y > Field.yMax - radius)
            return false;
        foreach (Rect wall in Buildings)
            if (point.x > wall.xMin - radius && point.x < wall.xMax + radius
                && point.y > wall.yMin - radius && point.y < wall.yMax + radius)
                return false;
        return true;
    }

    internal static float Travel(Vector2 from, Vector2 direction, float distance, float radius)
    {
        Vector2 min = Field.min + Vector2.one * radius, max = Field.max - Vector2.one * radius;
        if (Mathf.Abs(direction.x) > .00001f)
            distance = Mathf.Min(distance, ((direction.x > 0 ? max.x : min.x) - from.x) / direction.x);
        if (Mathf.Abs(direction.y) > .00001f)
            distance = Mathf.Min(distance, ((direction.y > 0 ? max.y : min.y) - from.y) / direction.y);
        foreach (Rect wall in Buildings)
        {
            float entry = 0f, exit = distance;
            if (ClipAxis(from.x, direction.x, wall.xMin - radius, wall.xMax + radius, ref entry, ref exit)
                && ClipAxis(from.y, direction.y, wall.yMin - radius, wall.yMax + radius, ref entry, ref exit))
                distance = entry;
        }
        return Mathf.Max(0f, distance);
    }

    internal static bool Clear(Vector2 from, Vector2 to, float radius = 0f)
    {
        Vector2 delta = to - from;
        float distance = delta.magnitude;
        return distance < .001f || Travel(from, delta / distance, distance, radius) >= distance - .001f;
    }

    private static bool ClipAxis(float origin, float direction, float min, float max, ref float entry, ref float exit)
    {
        if (Mathf.Abs(direction) < .00001f)
            return origin > min && origin < max;
        float first = (min - origin) / direction, last = (max - origin) / direction;
        entry = Mathf.Max(entry, Mathf.Min(first, last));
        exit = Mathf.Min(exit, Mathf.Max(first, last));
        return exit > entry;
    }
}

internal sealed class ArenaPaths
{
    private const int Count = ArenaMap.Width * ArenaMap.Height;
    private readonly bool[] walkable = new bool[Count];
    private readonly int[] queue = new int[Count];
    private readonly Dictionary<int, short[]> fields = new();
    private readonly Stack<short[]> pool = new();

    internal ArenaPaths()
    {
        for (int cell = 0; cell < Count; cell++)
            walkable[cell] = ArenaMap.CanStand(Point(cell), ArenaMap.MonsterRadius + .04f);
    }

    internal void Refresh()
    {
        foreach (short[] field in fields.Values)
            pool.Push(field);
        fields.Clear();
    }

    internal Vector2 NextStep(Vector2 from, Vector2 target)
    {
        if (ArenaMap.Clear(from, target, ArenaMap.MonsterRadius))
            return target;

        int start = Cell(from), goal = Cell(target);
        if (!fields.TryGetValue(goal, out short[] distance))
        {
            distance = pool.Count > 0 ? pool.Pop() : new short[Count];
            Build(goal, distance);
            fields.Add(goal, distance);
        }

        int best = start;
        for (int side = 0; side < 4; side++)
        {
            int neighbour = Neighbour(start, side);
            if (neighbour >= 0 && distance[neighbour] >= 0
                && (distance[best] < 0 || distance[neighbour] < distance[best])
                && ArenaMap.Clear(from, Point(neighbour), ArenaMap.MonsterRadius))
                best = neighbour;
        }
        return Point(best);
    }

    private void Build(int goal, short[] distance)
    {
        System.Array.Fill(distance, (short)-1);
        int read = 0, written = 1;
        queue[0] = goal;
        distance[goal] = 0;
        while (read < written)
        {
            int cell = queue[read++];
            for (int side = 0; side < 4; side++)
            {
                int neighbour = Neighbour(cell, side);
                if (neighbour < 0 || !walkable[neighbour] || distance[neighbour] >= 0)
                    continue;
                distance[neighbour] = (short)(distance[cell] + 1);
                queue[written++] = neighbour;
            }
        }
    }

    private int Cell(Vector2 point)
    {
        Vector2 local = point - ArenaMap.Field.min;
        int x = Mathf.Clamp(Mathf.FloorToInt(local.x), 0, ArenaMap.Width - 1);
        int y = Mathf.Clamp(Mathf.FloorToInt(local.y), 0, ArenaMap.Height - 1);
        int cell = x + y * ArenaMap.Width;
        if (walkable[cell])
            return cell;
        int best = cell;
        float bestDistance = float.PositiveInfinity;
        for (int row = Mathf.Max(0, y - 2); row <= Mathf.Min(ArenaMap.Height - 1, y + 2); row++)
        for (int column = Mathf.Max(0, x - 2); column <= Mathf.Min(ArenaMap.Width - 1, x + 2); column++)
        {
            int candidate = column + row * ArenaMap.Width;
            float distance = (Point(candidate) - point).sqrMagnitude;
            if (walkable[candidate] && distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }
        return best;
    }

    private static Vector2 Point(int cell) => ArenaMap.Field.min
        + new Vector2(cell % ArenaMap.Width + .5f, cell / ArenaMap.Width + .5f);

    private static int Neighbour(int cell, int side) => side switch
    {
        0 => cell % ArenaMap.Width == 0 ? -1 : cell - 1,
        1 => cell % ArenaMap.Width == ArenaMap.Width - 1 ? -1 : cell + 1,
        2 => cell < ArenaMap.Width ? -1 : cell - ArenaMap.Width,
        _ => cell >= Count - ArenaMap.Width ? -1 : cell + ArenaMap.Width
    };
}
