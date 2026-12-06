using System;
using System.Collections.Generic;
using UnityEngine;

internal enum TdMatchMode : byte
{
    Duel2P,
    Triad3P,
    Ffa4P,
    Team2v2
}
internal enum TdMatchPhase : byte
{
    Lobby,
    Countdown,
    CardDesign,
    Battle,
    Results
}

internal interface ITdBoardMap
{
    TdMatchMode Mode { get; }
    int PlayerCount { get; }
    int CellCount { get; }
    Rect WorldBounds { get; }
    IReadOnlyList<Vector2> Boundary { get; }
    byte TeamForSlot(int slot);
    int BaseCell(int slot);
    Vector2 BaseWorldPosition(int slot);
    float BaseRadius { get; }
    bool IsInsideBoard(Vector2 world, float margin = 0f);
    bool TryWorldToCell(Vector2 world, out int cellId);
    Vector2 CellToWorld(int cellId);
    int GetCellPolygon(int cellId, Span<Vector2> vertices);
    bool IsObstacle(int cellId);
    bool IsWalkable(int cellId);
    bool IsDeployable(int slot, int cellId);
    int GetNeighbors(int cellId, Span<int> buffer);
    bool CanStand(Vector2 world, float radius);
    float Travel(Vector2 from, Vector2 direction, float distance, float radius);
    Vector2 Slide(Vector2 from, Vector2 delta, float radius);
    bool Clear(Vector2 from, Vector2 to, float radius = 0f);
    Vector2 NextStep(Vector2 from, int targetCellId, float radius);
}

internal abstract class TdBoardMap : ITdBoardMap
{
    internal static readonly Vector2 TdArenaCenter = new(460f, 108f);
    private readonly bool[] blocked;
    private readonly List<Vector2[]> walls = new();
    private readonly Dictionary<(int, float), short[]> fields = new();
    protected Vector2[] boundary;
    public IReadOnlyList<Vector2> Boundary => boundary;
    protected TdBoardMap(TdMatchMode mode, int count)
    {
        Mode = mode;
        blocked = new bool[count];
    }
    internal const float DesignRadius = .45f;

    internal static Vector2 DesignSpawn(ITdBoardMap map, int slot)
    {
        Vector2 tower = map.BaseWorldPosition(slot);
        Vector2 inward = (TdArenaCenter - tower).normalized;
        // Stand beside the tower nameplate, including at the camera-facing vertex.
        Vector2 desired = tower + inward * 3.5f + new Vector2(inward.y, -inward.x) * 2.5f;
        int nearest = -1;
        float distance = float.PositiveInfinity;
        for (int i = 0; i < map.CellCount; i++)
        {
            Vector2 center = map.CellToWorld(i);
            float d = (center - desired).sqrMagnitude;
            if (d >= distance || !map.IsDeployable(slot, i) || !map.CanStand(center, DesignRadius)) continue;
            nearest = i;
            distance = d;
        }
        if (nearest < 0) throw new InvalidOperationException("塔防席位缺少可站立的部署格");
        return map.CellToWorld(nearest);
    }

    public TdMatchMode Mode { get; }
    public int PlayerCount => Mode == TdMatchMode.Duel2P ? 2 : Mode == TdMatchMode.Triad3P ? 3 : 4;
    public int CellCount => blocked.Length;
    public Rect WorldBounds { get; protected set; }
    public float BaseRadius => .95f;
    public byte TeamForSlot(int slot) => (byte)(Mode == TdMatchMode.Team2v2 ? slot / 2 + 1 : slot + 1);
    public abstract int BaseCell(int slot);
    public Vector2 BaseWorldPosition(int slot) => CellToWorld(BaseCell(slot));
    public abstract Vector2 CellToWorld(int id);
    public abstract bool TryWorldToCell(Vector2 world, out int cellId);
    public abstract int GetCellPolygon(int id, Span<Vector2> vertices);
    public abstract int GetNeighbors(int id, Span<int> buffer);
    protected abstract bool InTerritory(int slot, int id);
    public bool IsObstacle(int id) => (uint)id < CellCount && blocked[id];
    public bool IsWalkable(int id) => (uint)id < CellCount && !blocked[id];

    protected void Block(int id)
    {
        if (blocked[id]) return;
        blocked[id] = true;
        Span<Vector2> vertices = stackalloc Vector2[4];
        int n = GetCellPolygon(id, vertices);
        walls.Add(vertices.Slice(0, n).ToArray());
    }

    public bool IsDeployable(int slot, int id)
    {
        if ((uint)slot >= PlayerCount || !IsWalkable(id) || !InTerritory(slot, id)) return false;
        Span<Vector2> polygon = stackalloc Vector2[4];
        int n = GetCellPolygon(id, polygon);
        for (int s = 0; s < PlayerCount; s++)
            if (Touches(polygon.Slice(0, n), BaseWorldPosition(s), BaseRadius)) return false;
        return true;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    private static bool Inside(ReadOnlySpan<Vector2> polygon, Vector2 p, float margin)
    {
        for (int i = 0; i < polygon.Length; i++)
        {
            var edge = polygon[(i + 1) % polygon.Length] - polygon[i];
            if (!(Cross(edge, p - polygon[i]) >= margin * edge.magnitude - .000025f)) return false;
        }
        return true;
    }
    public bool IsInsideBoard(Vector2 world, float margin = 0f) => Inside(boundary, world, margin);

    private static bool Touches(ReadOnlySpan<Vector2> poly, Vector2 p, float radius)
    {
        if (Inside(poly, p, 0)) return true;
        for (int i = 0; i < poly.Length; i++)
        {
            var edge = poly[(i + 1) % poly.Length] - poly[i];
            var delta = p - poly[i];
            var closest = edge * Mathf.Clamp01(Vector2.Dot(delta, edge) / edge.sqrMagnitude);
            if ((delta - closest).sqrMagnitude < radius * radius) return true;
        }
        return false;
    }
    public bool CanStand(Vector2 world, float radius)
    {
        if (!IsInsideBoard(world, radius)) return false;
        foreach (var wall in walls)
            if (Touches(wall, world, radius)) return false;
        return true;
    }

    // Sweep the disc against edge offsets and round vertex caps. Clipping only
    // against offset half-planes would incorrectly block the corners of triangles.
    public float Travel(Vector2 from, Vector2 direction, float distance, float radius)
    {
        if (!(distance > 0) || direction.sqrMagnitude < 1e-12f || !CanStand(from, radius)) return 0;
        direction.Normalize();
        float end = ContactDistance(from, direction, distance, radius, out _);
        return end < distance ? Mathf.Max(0, end - .00004f) : distance;
    }

    public Vector2 Slide(Vector2 from, Vector2 delta, float radius)
    {
        float length = delta.magnitude;
        if (length < .00001f || !CanStand(from, radius)) return from;
        Vector2 direction = delta / length;
        float contact = ContactDistance(from, direction, length, radius, out var normal);
        if (contact >= length) return CanStand(from + delta, radius) ? from + delta : from;
        Vector2 stop = from + direction * Mathf.Max(0, contact - .00004f);
        Vector2 remainder = direction * (length - Mathf.Max(0, contact));
        Vector2 tangent = remainder - normal * Vector2.Dot(remainder, normal);
        if (!CanStand(stop, radius)) return from;
        Vector2 end = stop + tangent.normalized * Travel(stop, tangent, tangent.magnitude, radius);
        // At a triangle vertex a projected tangent can round a few microns into the adjacent face.
        return CanStand(end, radius) ? end : stop;
    }

    private float ContactDistance(Vector2 from, Vector2 direction, float distance, float radius, out Vector2 normal)
    {
        float end = distance;
        normal = Vector2.zero;
        for (int i = 0; i < boundary.Length; i++)
        {
            var a = boundary[i];
            var edge = (boundary[(i + 1) % boundary.Length] - a).normalized;
            float rate = Cross(edge, direction);
            if (rate >= -.000001f) continue;
            float hit = (radius - Cross(edge, from - a)) / rate;
            if (hit < end) { end = hit; normal = new Vector2(-edge.y, edge.x); }
        }
        foreach (var wall in walls)
            for (int i = 0; i < wall.Length; i++)
            {
                var a = wall[i];
                var side = wall[(i + 1) % wall.Length] - a;
                float length = side.magnitude;
                var tangent = side / length;
                float rate = Cross(tangent, direction);
                if (rate > .000001f)
                {
                    float t = (-radius - Cross(tangent, from - a)) / rate;
                    float along = Vector2.Dot(from - a + direction * t, tangent);
                    if (t >= -.00001f && t <= end && along >= -.00001f && along <= length + .00001f)
                    {
                        end = t;
                        normal = new Vector2(tangent.y, -tangent.x);
                    }
                }
                if (radius > 0 && Vector2.Dot(a - from, direction) > 0 &&
                    FormCombatGeometry.TryBulletContact(a - from, direction, end, radius, out float contact) && contact < end)
                {
                    end = contact;
                    normal = (from + direction * contact - a).normalized;
                }
            }
        return end;
    }
    public bool Clear(Vector2 from, Vector2 to, float radius = 0f)
    {
        Vector2 delta = to - from;
        if (!CanStand(to, radius) || !CanStand(from, radius)) return false;
        float length = delta.magnitude;
        // Compare the contact itself, before Travel backs off its safe movement endpoint.
        return length == 0 || ContactDistance(from, delta / length, length, radius, out _) >= length - .000005f;
    }

    public Vector2 NextStep(Vector2 from, int targetCellId, float radius)
    {
        if (!IsWalkable(targetCellId) || !TryWorldToCell(from, out int start)) return from;
        Vector2 goal = CellToWorld(targetCellId);
        if (Clear(from, goal, radius)) return goal;
        if (!fields.TryGetValue((targetCellId, radius), out var field))
        {
            // Use a radius-aware field; a wide unit cannot use every corner a point can.
            field = new short[CellCount];
            Array.Fill(field, (short)-1);
            var queue = new Queue<int>();
            int root = targetCellId;
            if (!CanStand(goal, radius))
            {
                root = -1;
                float nearest = float.PositiveInfinity;
                for (int i = 0; i < CellCount; i++)
                {
                    float d = (CellToWorld(i) - goal).sqrMagnitude;
                    if (d >= nearest || !IsWalkable(i) || !CanStand(CellToWorld(i), radius) ||
                        !Clear(CellToWorld(i), goal)) continue;
                    nearest = d;
                    root = i;
                }
                if (root < 0) return from;
            }
            field[root] = 0;
            queue.Enqueue(root);
            Span<int> adjacent = stackalloc int[4];
            while (queue.Count != 0)
            {
                int cell = queue.Dequeue();
                int n = GetNeighbors(cell, adjacent);
                for (int i = 0; i < n; i++)
                {
                    int k = adjacent[i];
                    if (field[k] >= 0 || !IsWalkable(k) || !Clear(CellToWorld(cell), CellToWorld(k), radius)) continue;
                    field[k] = (short)(field[cell] + 1);
                    queue.Enqueue(k);
                }
            }
            // Generated free-room radii vary by deck. Bound the immutable geometry cache.
            if (fields.Count >= 256) fields.Clear();
            fields.Add((targetCellId, radius), field);
        }
        int best = start;
        Span<int> neighbors = stackalloc int[4];
        int count = GetNeighbors(start, neighbors);
        for (int i = 0; i < count; i++)
        {
            int k = neighbors[i];
            if (field[k] >= 0 && (field[best] < 0 || field[k] < field[best]) && Clear(from, CellToWorld(k), radius))
                best = k;
        }
        // A disc can stand near a cell edge even when that cell's center is unusable.
        if (field[best] < 0 || !Clear(from, CellToWorld(best), radius))
        {
            float nearest = float.PositiveInfinity;
            best = -1;
            for (int k = 0; k < CellCount; k++)
            {
                float d = (CellToWorld(k) - from).sqrMagnitude;
                if (field[k] < 0 || d >= nearest || !Clear(from, CellToWorld(k), radius)) continue;
                best = k;
                nearest = d;
            }
            if (best < 0) return from;
        }
        if (field[best] == 0 && Clear(from, goal))
        {
            var delta = goal - from;
            var end = from + delta.normalized * Travel(from, delta, delta.magnitude, radius);
            if ((goal - end).sqrMagnitude <= (goal - CellToWorld(best)).sqrMagnitude) return end;
        }
        return CellToWorld(best);
    }
}

internal sealed class SquareBoardMap : TdBoardMap
{
    internal const int GridSize = 24;
    internal const float CellSize = 1.25f;
    private Vector2 Origin => WorldBounds.min;
    internal SquareBoardMap(TdMatchMode mode = TdMatchMode.Duel2P, bool withObstacles = true)
        : base(mode, GridSize * GridSize)
    {
        if (mode is not(TdMatchMode.Duel2P or TdMatchMode.Ffa4P or TdMatchMode.Team2v2))
            throw new ArgumentOutOfRangeException(nameof(mode));
        Vector2 size = Vector2.one * (GridSize * CellSize);
        WorldBounds = new Rect(TdArenaCenter - size * .5f, size);
        boundary = new[] { Origin, Origin + Vector2.right * size.x, Origin + size, Origin + Vector2.up * size.y };
        if (withObstacles)
            for (int i = 0; i < CellCount; i++)
            {
                int x = i % GridSize, y = i / GridSize;
                if (Math.Min(x, 23 - x) is 7 or 8 && Math.Min(y, 23 - y) is 7 or 8) Block(i);
            }
    }
    public override int BaseCell(int slot) => slot switch {
        0 => 25,
        1 when Mode == TdMatchMode.Duel2P => 22 * 24 + 22,
        1 => 46,
        2 => 22 * 24 + 22,
        3 => 22 * 24 + 1,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };
    protected override bool InTerritory(int slot, int id)
    {
        int corner = BaseCell(slot);
        int dx = corner % 24 == 1 ? id % 24 : 23 - id % 24;
        int dy = corner / 24 == 1 ? id / 24 : 23 - id / 24;
        return dx + dy <= 10 && Math.Max(dx, dy) <= 7;
    }
    public override Vector2 CellToWorld(int id) => Origin + new Vector2(id % 24 + .5f, id / 24 + .5f) * CellSize;
    public override bool TryWorldToCell(Vector2 p, out int id)
    {
        id = -1;
        if (!IsInsideBoard(p)) return false;
        Vector2 local = (p - Origin) / CellSize;
        id = Mathf.Clamp(Mathf.FloorToInt(local.y), 0, 23) * 24 + Mathf.Clamp(Mathf.FloorToInt(local.x), 0, 23);
        return true;
    }
    public override int GetCellPolygon(int id, Span<Vector2> v)
    {
        var a = Origin + new Vector2(id % 24, id / 24) * CellSize;
        v[0] = a;
        v[1] = a + Vector2.right * CellSize;
        v[2] = a + Vector2.one * CellSize;
        v[3] = a + Vector2.up * CellSize;
        return 4;
    }
    public override int GetNeighbors(int id, Span<int> b)
    {
        int n = 0;
        if (id % 24 > 0) b[n++] = id - 1;
        if (id % 24 < 23) b[n++] = id + 1;
        if (id >= 24) b[n++] = id - 24;
        if (id < 24 * 23) b[n++] = id + 24;
        return n;
    }
}

internal sealed class TriangleBoardMap : TdBoardMap
{
    internal const int N = 24;
    internal const float CellSize = 1.55f;
    private const float Height = CellSize * .8660254037844386f;
    private readonly Vector2 top = TdArenaCenter + Vector2.up * (N * Height * 2f / 3f);
    private Vector2 Vertex(int row, int k) => top + new Vector2((k - row * .5f) * CellSize, -row * Height);
    internal TriangleBoardMap(bool withObstacles = true) : base(TdMatchMode.Triad3P, N * N)
    {
        boundary = new[] { top, Vertex(N, 0), Vertex(N, N) };
        WorldBounds = new Rect(Vertex(N, 0), new Vector2(N * CellSize, N * Height));
        if (withObstacles)
        {
            // Integer barycentric triples of upright faces rotate by cyclic permutation.
            for (int r = 0; r < N; r++)
                for (int k = 0; k <= r; k++)
                {
                    int a = N - 1 - r, b = r - k, c = k;
                    if (Cluster(a, b, c) || Cluster(b, c, a) || Cluster(c, a, b)) Block(r * r + 2 * k);
                }
            Span<int> neighbors = stackalloc int[3];
            for (int id = 0; id < CellCount; id++)
                if (GetNeighbors(id, neighbors) == 3 && IsObstacle(neighbors[0]) &&
                    IsObstacle(neighbors[1]) && IsObstacle(neighbors[2])) Block(id);
        }
    }
    private static bool Cluster(int a, int b, int c) => a >= 12 && a <= 13 && b >= 5 && c >= 5;
    public override int BaseCell(int slot) => slot switch {
        0 => 2 * 2 + 2,
        1 => 22 * 22 + 2,
        2 => 22 * 22 + 42,
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };
    protected override bool InTerritory(int slot, int id)
    {
        int r = (int)Math.Sqrt(id), col = id - r * r, k = col / 2;
        // Sum of each vertex's integer barycentric coordinate over this face.
        int apex = 3 * (N - r) - ((col & 1) == 0 ? 2 : 1), right = 3 * k + ((col & 1) == 0 ? 1 : 2);
        return (slot == 0 ? apex : slot == 1 ? 3 * N - apex - right : right) >= 3 * (N - 8);
    }
    public override Vector2 CellToWorld(int id)
    {
        int r = (int)Math.Sqrt(id), col = id - r * r;
        return top + new Vector2((col - r) * CellSize * .5f, -(r + ((col & 1) == 0 ? 2f / 3f : 1f / 3f)) * Height);
    }
    public override int GetCellPolygon(int id, Span<Vector2> v)
    {
        int r = (int)Math.Sqrt(id), col = id - r * r, k = col / 2;
        if ((col & 1) == 0)
        {
            v[0] = Vertex(r, k);
            v[1] = Vertex(r + 1, k);
            v[2] = Vertex(r + 1, k + 1);
        }
        else
        {
            v[0] = Vertex(r, k);
            v[1] = Vertex(r + 1, k + 1);
            v[2] = Vertex(r, k + 1);
        }
        return 3;
    }
    public override bool TryWorldToCell(Vector2 p, out int id)
    {
        id = -1;
        if (!IsInsideBoard(p)) return false;
        float depth = (top.y - p.y) / Height;
        int r = Mathf.Clamp(Mathf.FloorToInt(depth), 0, N - 1);
        float t = Mathf.Clamp01(depth - r), x = (p.x - top.x) / CellSize + r * .5f;
        int k = Mathf.FloorToInt(x + t * .5f);
        int col = 2 * k + (x - k > t * .5f ? 1 : 0);
        id = r * r + Mathf.Clamp(col, 0, 2 * r);
        return true;
    }
    public override int GetNeighbors(int id, Span<int> b)
    {
        int r = (int)Math.Sqrt(id), col = id - r * r, n = 0;
        if (col > 0) b[n++] = id - 1;
        if (col < 2 * r) b[n++] = id + 1;
        if ((col & 1) == 1)
            b[n++] = (r - 1) * (r - 1) + col - 1;
        else if (r + 1 < N)
            b[n++] = (r + 1) * (r + 1) + col + 1;
        return n;
    }
}
