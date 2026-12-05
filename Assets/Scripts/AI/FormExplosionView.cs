using UnityEngine;

// Multi-layered crisp pixel explosion shared by blasts, bombs, and triggered traps.
internal sealed class FormExplosionView
{
    internal const float Duration = FormCombatWorld.ExplosionLifetime;
    private const int RingSegments = 48;
    private const int RayCount = 8;

    private struct Particle
    {
        internal SpriteRenderer Renderer;
        internal Vector2 Direction;
        internal float Distance, Size, Delay, Lift, Spin;
    }

    private static Sprite puff, starburst, groundDisc, spark;
    private static Material lineMaterial;
    private readonly SpriteRenderer core, groundFlash;
    private readonly LineRenderer outerWave, innerWave;
    private readonly LineRenderer[] rays = new LineRenderer[RayCount];
    private readonly Particle[] flames = new Particle[8];
    private readonly Particle[] embers = new Particle[18];
    private readonly Particle[] smoke = new Particle[7];
    private readonly float rayOffset;

    internal FormExplosionView(Transform parent, Sprite flashSprite, uint seed)
    {
        puff ??= MakePuff();
        starburst ??= MakeStarburst();
        groundDisc ??= MakeGroundDisc();
        spark ??= MakeSpark();
        lineMaterial ??= new Material(Shader.Find("Sprites/Default"));

        var random = new System.Random(unchecked((int)seed));
        rayOffset = (float)random.NextDouble() * Mathf.PI * 2f;

        groundFlash = CreateSprite(parent, "爆心地面闪光", groundDisc, 1);
        outerWave = CreateLine(parent, "爆炸冲击波", 1, loop: true, RingSegments);
        innerWave = CreateLine(parent, "爆炸内波", 1, loop: true, RingSegments);
        for (int i = 0; i < RayCount; i++)
            rays[i] = CreateLine(parent, "爆裂射线", 10, loop: false, 2);

        core = CreateSprite(parent, "爆心星芒", starburst, 12);
        MakeParticles(flames, parent, "像素火团", puff, 10, random);
        MakeParticles(embers, parent, "像素火星", spark, 11, random);
        MakeParticles(smoke, parent, "余烟", puff, 8, random);
    }

    private static SpriteRenderer CreateSprite(Transform parent, string label, Sprite source, int order)
    {
        var item = new GameObject(label, typeof(SpriteRenderer));
        item.transform.SetParent(parent, false);
        var renderer = item.GetComponent<SpriteRenderer>();
        renderer.sprite = source;
        renderer.sortingOrder = order;
        return renderer;
    }

    private static LineRenderer CreateLine(Transform parent, string label, int order, bool loop, int count)
    {
        var item = new GameObject(label);
        item.transform.SetParent(parent, false);
        var line = item.AddComponent<LineRenderer>();
        line.sharedMaterial = lineMaterial;
        line.positionCount = count;
        line.loop = loop;
        line.useWorldSpace = true;
        line.sortingOrder = order;
        return line;
    }

    private static void MakeParticles(Particle[] particles, Transform parent, string label, Sprite sprite, int order,
        System.Random random)
    {
        float spin = (float)random.NextDouble() * Mathf.PI * 2f;
        for (int i = 0; i < particles.Length; i++)
        {
            float angle = spin + (i + (float)random.NextDouble() * .6f) * (Mathf.PI * 2f / particles.Length);
            particles[i] = new Particle
            {
                Renderer = CreateSprite(parent, label, sprite, order),
                Direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)),
                Distance = Mathf.Lerp(.42f, 1.02f, (float)random.NextDouble()),
                Size = Mathf.Lerp(.70f, 1.28f, (float)random.NextDouble()),
                Delay = (float)random.NextDouble() * .10f,
                Lift = Mathf.Lerp(.45f, 1.05f, (float)random.NextDouble()),
                Spin = Mathf.Lerp(-260f, 260f, (float)random.NextDouble())
            };
        }
    }

    internal void Draw(Vector2 point, float radius, float time, Quaternion billboard)
    {
        float scale = Mathf.Clamp(radius, .55f, 5f);
        bool clip = ArenaWallClip.ActiveAt(point);
        Vector3 origin = (Vector3)point + Vector3.back * .42f;
        Vector3 up = billboard * Vector3.up;

        // 1. Ground flash & scorch disc.
        float gFlash = 1f - Mathf.Clamp01(time / .22f);
        float gScorch = Mathf.Clamp01(1f - Mathf.Max(0f, time - .14f) / .78f);
        Color discColor = time < .18f
            ? Color.Lerp(new Color(1f, .96f, .78f, .92f), new Color(1f, .46f, .14f, .62f), time / .18f)
            : new Color(.30f, .12f, .14f, .48f * gScorch * gScorch);
        float discScale = scale * 2f * Mathf.Lerp(.55f, 1.02f, 1f - gFlash * gFlash);
        groundFlash.transform.SetPositionAndRotation((Vector3)point + Vector3.back * .05f, Quaternion.identity);
        groundFlash.transform.localScale = Vector3.one * discScale;
        groundFlash.color = discColor;

        // 2. Wall-clipped double kinetic shockwave rings.
        float waveT = Mathf.Clamp01(time / .68f);
        float waveEase = 1f - (1f - waveT) * (1f - waveT) * (1f - waveT);
        Color outerColor = Color.Lerp(new Color(1f, .96f, .74f, 1f), new Color(1f, .34f, .12f, 0f), waveT);
        outerColor.a = (1f - waveT) * (1f - waveT) * .96f;
        DrawClippedRing(outerWave, point, scale * Mathf.Lerp(.16f, 1.04f, waveEase), .09f, outerColor,
            Mathf.Lerp(.14f, .022f, waveT), clip);

        float innerT = Mathf.Clamp01((time - .06f) / .72f);
        if (innerT > 0f && innerT < 1f)
        {
            innerWave.enabled = true;
            float innerEase = 1f - (1f - innerT) * (1f - innerT);
            Color innerColor = Color.Lerp(new Color(1f, .76f, .28f, .9f), new Color(.86f, .22f, .16f, 0f), innerT);
            innerColor.a = (1f - innerT) * .78f;
            DrawClippedRing(innerWave, point, scale * Mathf.Lerp(.10f, .82f, innerEase), .10f, innerColor,
                Mathf.Lerp(.095f, .016f, innerT), clip);
        }
        else innerWave.enabled = false;

        // 3. Crisp pixel starburst core snap.
        float coreT = Mathf.Clamp01(time / .36f);
        if (coreT < 1f)
        {
            core.enabled = true;
            float pop = coreT < .20f ? Mathf.Lerp(.45f, 1.28f, coreT / .20f)
                : Mathf.Lerp(1.28f, 1.55f, (coreT - .20f) / .80f);
            Color coreColor = coreT < .28f
                ? Color.Lerp(new Color(1f, 1f, .92f, 1f), new Color(1f, .78f, .30f, .95f), coreT / .28f)
                : Color.Lerp(new Color(1f, .78f, .30f, .95f), new Color(.98f, .28f, .10f, 0f), (coreT - .28f) / .72f);
            coreColor.a = (1f - coreT * coreT);
            Paint(core, origin + up * (.16f * scale), billboard * Quaternion.Euler(0f, 0f, time * 75f),
                scale * .95f * pop, coreColor);
        }
        else core.enabled = false;

        // 4. Radial kinetic blast rays (wall-clipped).
        float rayT = Mathf.Clamp01(time / .42f);
        for (int i = 0; i < RayCount; i++)
        {
            LineRenderer ray = rays[i];
            if (rayT >= 1f) { ray.enabled = false; continue; }
            ray.enabled = true;
            float angle = rayOffset + i * (Mathf.PI * 2f / RayCount) + ((i & 1) == 0 ? .08f : -.08f);
            Vector2 dir = new(Mathf.Cos(angle), Mathf.Sin(angle));
            float reach = ((i & 1) == 0 ? 1.02f : .78f) * scale;
            float maxDist = clip ? ArenaWallClip.RayDistance(point, dir, reach) : reach;
            float ease = 1f - (1f - rayT) * (1f - rayT);
            float head = Mathf.Min(maxDist, reach * Mathf.Lerp(.22f, 1.0f, ease));
            float tail = Mathf.Min(head, reach * Mathf.Lerp(.04f, .72f, rayT));
            float liftHead = .36f + .26f * scale * ease;
            float liftTail = .30f + .16f * scale * rayT;
            ray.SetPosition(0, (Vector3)(point + dir * tail) + Vector3.back * liftTail);
            ray.SetPosition(1, (Vector3)(point + dir * head) + Vector3.back * liftHead);
            float alpha = (1f - rayT) * (1f - rayT);
            ray.startColor = new Color(1f, .44f, .14f, alpha * .55f);
            ray.endColor = new Color(1f, .96f, .72f, alpha);
            ray.startWidth = Mathf.Lerp(.018f, .006f, rayT);
            ray.endWidth = Mathf.Lerp(.095f, .022f, rayT) * Mathf.Clamp(scale * .7f, .7f, 1.45f);
        }

        // 5. Layered 3-tone pixel fireball plumes (wall-clipped).
        foreach (Particle particle in flames)
        {
            float t = Mathf.Clamp01((time - particle.Delay * .35f) / .56f);
            if (t <= 0f || t >= 1f) { particle.Renderer.enabled = false; continue; }
            particle.Renderer.enabled = true;
            float outward = 1f - (1f - t) * (1f - t);
            float rawDist = particle.Distance * .58f * scale * outward;
            float clampedDist = clip ? ArenaWallClip.RayDistance(point, particle.Direction, rawDist) : rawDist;
            Vector3 center = origin + (Vector3)(particle.Direction * clampedDist)
                + up * (scale * particle.Lift * Mathf.Lerp(.06f, .42f, outward));
            Color color = t < .38f
                ? Color.Lerp(new Color(1f, .94f, .62f), new Color(1f, .52f, .14f), t / .38f)
                : Color.Lerp(new Color(1f, .52f, .14f), new Color(.52f, .14f, .22f), (t - .38f) / .62f);
            color.a = (1f - t * t) * Mathf.Lerp(.75f, 1f, outward);
            Paint(particle.Renderer, center, billboard * Quaternion.Euler(0f, 0f, particle.Spin * t * .25f),
                scale * .62f * particle.Size * Mathf.Lerp(.35f, 1.02f, outward), color);
        }

        // 6. High-velocity pixel embers & debris (gravity arc, wall-clipped).
        foreach (Particle particle in embers)
        {
            float t = Mathf.Clamp01((time - particle.Delay * .3f) / .82f);
            if (t <= 0f || t >= 1f) { particle.Renderer.enabled = false; continue; }
            particle.Renderer.enabled = true;
            float outward = 1f - (1f - t) * (1f - t);
            float rawDist = particle.Distance * 1.08f * scale * outward;
            float clampedDist = clip ? ArenaWallClip.RayDistance(point, particle.Direction, rawDist) : rawDist;
            Vector3 center = origin + (Vector3)(particle.Direction * clampedDist)
                + up * (scale * particle.Lift * (.10f + Mathf.Sin(Mathf.PI * t) * .48f));
            Color color = Color.Lerp(new Color(1f, .98f, .70f), new Color(1f, .26f, .08f), t);
            color.a = 1f - t * t;
            float size = scale * particle.Size * Mathf.Lerp(.11f, .03f, t);
            Paint(particle.Renderer, center, billboard * Quaternion.Euler(0f, 0f, particle.Spin * t), size, color);
        }

        // 7. Dark indigo-plum pixel smoke billows (matches dark slate arena).
        foreach (Particle particle in smoke)
        {
            float t = Mathf.Clamp01((time - .14f - particle.Delay) / (.86f - particle.Delay));
            if (t <= 0f || t >= 1f) { particle.Renderer.enabled = false; continue; }
            particle.Renderer.enabled = true;
            float rawDist = particle.Distance * .74f * scale * Mathf.Lerp(.18f, 1f, t);
            float clampedDist = clip ? ArenaWallClip.RayDistance(point, particle.Direction, rawDist) : rawDist;
            Vector3 center = origin + (Vector3)(particle.Direction * clampedDist)
                + up * (scale * particle.Lift * Mathf.Lerp(.14f, .58f, t));
            Color color = Color.Lerp(new Color(.26f, .20f, .30f), new Color(.14f, .14f, .22f), t);
            color.a = Mathf.Min(t * 4.5f, 1f - t) * .68f;
            Paint(particle.Renderer, center, billboard * Quaternion.Euler(0f, 0f, particle.Spin * t * .15f),
                scale * .58f * particle.Size * Mathf.Lerp(.34f, .96f, t), color);
        }
    }

    private static void DrawClippedRing(LineRenderer line, Vector2 point, float radius, float height,
        Color color, float width, bool clip)
    {
        line.startColor = line.endColor = color;
        line.widthMultiplier = width;
        for (int i = 0; i < RingSegments; i++)
        {
            float angle = i * Mathf.PI * 2f / RingSegments;
            Vector2 ray = new(Mathf.Cos(angle), Mathf.Sin(angle));
            float dist = clip ? ArenaWallClip.RayDistance(point, ray, radius) : radius;
            line.SetPosition(i, (Vector3)(point + ray * dist) + Vector3.back * height);
        }
    }

    private static void Paint(SpriteRenderer renderer, Vector3 center, Quaternion rotation, float size, Color color)
    {
        renderer.transform.SetPositionAndRotation(center, rotation);
        renderer.transform.localScale = Vector3.one * size;
        renderer.color = color;
    }

    private static Sprite MakePuff()
    {
        string[] rows =
        {
            "......####......",
            "....##++++##....",
            "...#++****++#...",
            "..#++******++#..",
            ".#+**********+#.",
            ".#+***@@@@***+#.",
            "#++**@@@@@@**++#",
            "#++**@@@@@@**++#",
            "#+***@@@@@@***+#",
            "#+****@@@@****+#",
            ".#+**********+#.",
            ".##++******++##.",
            "..###++++++###..",
            "...##########...",
            ".....######.....",
            "................"
        };
        return BuildPixelSprite(rows, 16, c => c switch
        {
            '@' => new Color32(255, 250, 234, 255),
            '*' => new Color32(255, 232, 198, 255),
            '+' => new Color32(236, 198, 172, 255),
            '#' => new Color32(182, 146, 138, 255),
            _ => default
        });
    }

    private static Sprite MakeStarburst()
    {
        const int size = 24;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        float half = (size - 1) * .5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x - half) / half, dy = (y - half) / half;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            float ang = Mathf.Atan2(dy, dx);
            float spike = .52f + .44f * Mathf.Pow(Mathf.Abs(Mathf.Cos(ang * 4f)), 2.2f);
            if (r > spike) continue;
            float norm = r / spike;
            pixels[y * size + x] = norm < .38f ? new Color32(255, 255, 240, 255)
                : norm < .72f ? new Color32(255, 214, 112, 255)
                : new Color32(255, 118, 42, 240);
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, size, size), Vector2.one * .5f, size);
    }

    private static Sprite MakeGroundDisc()
    {
        const int size = 32;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        float half = (size - 1) * .5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x - half) / half, dy = (y - half) / half;
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            if (r > 1f) continue;
            // Crisp pixel-dithered radial falloff with a bright rim edge.
            float edge = r > .82f ? 1f - (r - .82f) / .18f : 1f - r * .55f;
            bool checker = ((x + y) & 1) == 0;
            if (r > .74f && !checker) edge *= .55f;
            byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(edge * 220f), 0, 255);
            pixels[y * size + x] = new Color32(255, 255, 255, a);
        }
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, size, size), Vector2.one * .5f, size);
    }

    private static Sprite MakeSpark()
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var c = new Color32(255, 255, 255, 255);
        tex.SetPixels32(new[] { c, c, c, c });
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, 2, 2), Vector2.one * .5f, 2f);
    }

    private static Sprite BuildPixelSprite(string[] rows, int width, System.Func<char, Color32> map)
    {
        var tex = new Texture2D(width, rows.Length, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[width * rows.Length];
        for (int y = 0; y < rows.Length; y++)
        for (int x = 0; x < width; x++)
            pixels[(rows.Length - 1 - y) * width + x] = map(rows[y][x]);
        tex.SetPixels32(pixels);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, width, rows.Length), Vector2.one * .5f, width);
    }
}
