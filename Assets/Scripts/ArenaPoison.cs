using UnityEngine;

// Pure shared geometry: server damage, client rendering, and AI use the same shrinking rectangle.
internal static class ArenaPoison
{
    internal const int FinalWave = 10;
    internal const double TickInterval = 2d;
    internal static float Progress(double now, double started, float duration)
        => started <= 0d ? 0f : Mathf.Clamp01((float)((now - started) / Mathf.Max(1f, duration)));

    internal static Rect SafeBounds(float progress)
    {
        Vector2 size = ArenaMap.Field.size * (1f - Mathf.Clamp01(progress));
        return new Rect(ArenaMap.Center - size * .5f, size);
    }

    internal static bool Contains(Rect safe, Vector2 point)
        => safe.width > .001f && safe.height > .001f && point.x > safe.xMin && point.x < safe.xMax
            && point.y > safe.yMin && point.y < safe.yMax;

    internal static float Depth(Rect safe, Vector2 point)
        => Mathf.Max(0f, Mathf.Max(Mathf.Abs(point.x - ArenaMap.Center.x) - safe.width * .5f,
            Mathf.Abs(point.y - ArenaMap.Center.y) - safe.height * .5f));

    internal static bool TrySafePoint(Rect safe, Vector2 from, out Vector2 destination)
    {
        destination = from;
        const float margin = .6f;
        if (safe.width <= margin * 2f || safe.height <= margin * 2f) return false;
        Vector2 nearest = new(Mathf.Clamp(from.x, safe.xMin + margin, safe.xMax - margin),
            Mathf.Clamp(from.y, safe.yMin + margin, safe.yMax - margin));
        if (ArenaMap.CanStand(nearest, ArenaMap.PlayerRadius)) { destination = nearest; return true; }
        float best = float.PositiveInfinity;
        // The map center contains a solid building, so never blindly path toward the center itself.
        for (float x = Mathf.Ceil(safe.xMin + margin - .5f) + .5f; x < safe.xMax - margin; x += 1f)
        for (float y = Mathf.Ceil(safe.yMin + margin - .5f) + .5f; y < safe.yMax - margin; y += 1f)
        {
            Vector2 point = new(x, y);
            if (x <= safe.xMin + margin || x >= safe.xMax - margin || y <= safe.yMin + margin || y >= safe.yMax - margin
                || !ArenaMap.CanStand(point, ArenaMap.PlayerRadius)) continue;
            float distance = (point - from).sqrMagnitude;
            if (distance < best) { best = distance; destination = point; }
        }
        return !float.IsPositiveInfinity(best);
    }
}
