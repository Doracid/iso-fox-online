using UnityEngine;

internal static partial class CapitalScenery
{
    private static void ResidentialRoof(MapGeometry mesh, Rect area, float eaves, ref float lift,
        Color roof, Color stone, int kind)
    {
        if (kind < 4)
        {
            GabledRoof(mesh, area, eaves, lift, roof, stone);
            return;
        }

        Rect rim = CapitalLayout.Centered(area.center, area.width + .32f, area.height + .32f);
        mesh.Prism(rim, eaves, eaves + .15f, roof, roof * .78f, roof * .9f);
        if (kind == 4)
        {
            lift = .46f;
            const float wall = .16f;
            mesh.Prism(new Rect(rim.xMin, rim.yMin, rim.width, wall), eaves + .15f, eaves + lift, stone, roof, stone);
            mesh.Prism(new Rect(rim.xMin, rim.yMax - wall, rim.width, wall), eaves + .15f, eaves + lift, stone, roof, stone);
            mesh.Prism(new Rect(rim.xMin, rim.yMin + wall, wall, rim.height - 2f * wall), eaves + .15f, eaves + lift, stone, roof, stone);
            mesh.Prism(new Rect(rim.xMax - wall, rim.yMin + wall, wall, rim.height - 2f * wall), eaves + .15f, eaves + lift, stone, roof, stone);
            return;
        }

        if (kind == 5 || kind == 6)
        {
            float rise = lift = kind == 5 ? 1.18f : 1.65f;
            const int sides = 12, rings = 4;
            float step = 2f * Mathf.PI / sides;
            for (int side = 0; side < sides; side++)
            {
                float angle = side * step;
                Color tint = roof * (.82f + .21f * Mathf.Cos(angle - .7f));
                for (int ring = 0; ring < rings - 1; ring++)
                    mesh.Quad(Point(angle, ring), Point(angle + step, ring),
                        Point(angle + step, ring + 1), Point(angle, ring + 1), tint);
                mesh.Triangle(Point(angle, rings - 1), Point(angle + step, rings - 1),
                    At(area.center, eaves + rise), tint);
            }

            Vector3 Point(float azimuth, int ring)
            {
                float elevation = ring * Mathf.PI * .5f / rings;
                Vector2 edge = new(Mathf.Cos(azimuth) * rim.width * .5f, Mathf.Sin(azimuth) * rim.height * .5f);
                return At(area.center + edge * Mathf.Cos(elevation), eaves + .15f + (rise - .15f) * Mathf.Sin(elevation));
            }
            return;
        }

        lift = Mathf.Max(2.35f, Mathf.Min(rim.width, rim.height) * .74f);
        Vector3 peak = At(area.center, eaves + lift);
        mesh.Triangle(At(rim.min, eaves + .15f), At(new Vector2(rim.xMax, rim.yMin), eaves + .15f), peak, roof);
        mesh.Triangle(At(new Vector2(rim.xMax, rim.yMin), eaves + .15f), At(rim.max, eaves + .15f), peak, roof * .75f);
        mesh.Triangle(At(rim.max, eaves + .15f), At(new Vector2(rim.xMin, rim.yMax), eaves + .15f), peak, roof * .83f);
        mesh.Triangle(At(new Vector2(rim.xMin, rim.yMax), eaves + .15f), At(rim.min, eaves + .15f), peak, roof * 1.08f);
    }

    internal static void MeadowFlowers(MapGeometry mesh, MoonlitForestMotes motes)
    {
        Color[] petals = { new Color32(251, 161, 192, 255), new Color32(246, 214, 135, 255),
            new Color32(165, 151, 232, 255), new Color32(235, 236, 209, 255) };
        for (int park = 0; park < CapitalLayout.Parks.Length; park++)
        {
            Rect lawn = CapitalLayout.Parks[park];
            for (int patch = 0; patch < 4; patch++)
            {
                if (patch >= 2 && park % 2 == 0) continue;
                Vector2 side = ParkCornerSide(patch);
                Vector2 center = ParkCorner(lawn, side) - side * .43f;
                int seed = 19 + park * 167 + patch * 39;
                for (int i = 0; i < 9; i++)
                {
                    int flower = seed + i * 19;
                    Vector2 p = center + new Vector2(Pattern(flower) - .5f, Pattern(flower + 37) - .5f) * .75f;
                    float height = .11f + .15f * Pattern(flower + 11);
                    float radius = .055f + .029f * Pattern(flower + 47);
                    mesh.Quad(At(p + Vector2.left * .012f, .03f), At(p + Vector2.right * .012f, .03f),
                        At(p + Vector2.right * .012f, height), At(p + Vector2.left * .012f, height),
                        new Color32(68, 121, 72, 255));
                    for (int petal = 0; petal < 5; petal++)
                    {
                        float angle = petal * Mathf.PI * .4f;
                        mesh.Quad(At(p, height), Polar(p, radius, angle - .34f, height + .015f),
                            Polar(p, radius * 1.32f, angle, height + .032f),
                            Polar(p, radius, angle + .34f, height + .015f), petals[(park + patch + i / 3) % petals.Length]);
                    }
                    if (i == 2 && (park + patch * 2) % 5 == 0)
                        motes.Add(At(p, height + .32f), new Color32(248, 223, 155, 155),
                            .10f, Pattern(seed + 83) * 6.28f, .22f, .35f);
                }
            }
        }
    }

    private static void GrassPavingEdge(MapGeometry floor, Vector2 center, Vector2 towardGrass,
        float length, float spacing, float depth, float reach, int seed, Color grass)
    {
        Vector2 tangent = CapitalLayout.Across(towardGrass);
        int count = Mathf.Max(1, Mathf.CeilToInt(length / spacing));
        float step = length / count;
        for (int i = 0; i < count; i++)
        {
            int key = seed + i * 31;
            Vector2 joint = center + tangent * ((i + .5f) * step - length * .5f);
            float width = step * (.53f + .37f * Pattern(key + 3));
            float amount = Pattern(key + 11);
            if (amount < .54f)
            {
                float projection = reach * (.30f + amount);
                Tile(joint + towardGrass * (projection * .40f), width, projection * 1.18f,
                    Color.Lerp(Slate * .81f, Slate * 1.03f, Pattern(key + 7)));
                if (Pattern(key + 17) > .64f)
                    Tile(joint + towardGrass * (projection + reach * .22f) + tangent * (step * .15f),
                        width * .39f, projection * .34f, Slate * .82f);
            }
            else
            {
                float intrusion = reach * (.21f + .70f * (amount - .54f));
                Tile(joint - towardGrass * intrusion * .26f, width, intrusion * 1.55f, grass);
                if (amount > .82f)
                    Tile(joint - towardGrass * (intrusion + reach * .10f) - tangent * step * .16f,
                        width * .36f, intrusion * .44f, Color.Lerp(grass, Moss, .22f));
            }
        }

        void Tile(Vector2 point, float width, float lengthAcross, Color color)
        {
            Vector2 size = new(Mathf.Abs(tangent.x) * width + Mathf.Abs(towardGrass.x) * lengthAcross,
                Mathf.Abs(tangent.y) * width + Mathf.Abs(towardGrass.y) * lengthAcross);
            floor.Tile(CapitalLayout.Centered(point, size.x, size.y), depth, color);
        }
    }

    internal const float SignElevation = 3.75f;

    internal static void EntranceSigns(MapGeometry mesh, Vector3 viewRight, Vector3 viewUp)
    {
        Vector3 right = new Vector3(viewRight.x, viewRight.y, 0f).normalized;
        if (right.sqrMagnitude < .5f) right = Vector3.right;
        Vector3 vertical = viewUp.normalized;
        foreach (var (center, mode) in CapitalLayout.Entrances)
        {
            if (mode == CapitalLayout.Activity.None) continue;
            Vector3 origin = At(center, SignElevation);
            Vector2 emblem = Vector2.zero;
            Color ink = mode switch
            {
                CapitalLayout.Activity.Trial => new Color32(144, 227, 190, 192),
                CapitalLayout.Activity.Arena => new Color32(149, 198, 255, 195),
                CapitalLayout.Activity.BossRaid => new Color32(246, 157, 184, 195),
                CapitalLayout.Activity.Challenge => new Color32(153, 230, 249, 192),
                _ => new Color32(252, 222, 144, 195)
            };
            Color metal = Color.Lerp(ink, new Color32(255, 242, 214, 218), .35f);
            Color shade = new Color(ink.r * .42f, ink.g * .48f, ink.b * .59f, .95f);
            Color shadow = new Color(ink.r * .29f, ink.g * .32f, ink.b * .42f, .97f);
            Color glow = new(ink.r, ink.g, ink.b, .18f);
            Color highlight = Color.Lerp(ink, new Color32(241, 251, 255, 244), .67f);
            Orbit(glow, .64f, .020f, 16f, 148f);
            Orbit(glow, .64f, .020f, 196f, 328f);
            Orbit(ink, .59f, .018f, 24f, 66f);
            Orbit(ink, .59f, .018f, 204f, 246f);
            Spark(new(-.57f, .28f), .067f);
            Spark(new(.56f, -.28f), .054f);
            Spark(new(.34f, .53f), .030f);
            switch (mode)
            {
                case CapitalLayout.Activity.Trial:
                    Orbit(ink, .45f, .025f, 121f, 191f);
                    Orbit(ink, .45f, .025f, 301f, 371f);
                    Sword(18f, 1.07f);
                    Spark(new(-.31f, .43f), .071f);
                    break;
                case CapitalLayout.Activity.Arena:
                    Fill(shadow, new(0f, -.45f), new(.33f, -.21f), new(.36f, .27f),
                        new(0f, .40f), new(-.36f, .27f), new(-.33f, -.21f));
                    Path(new(-.29f, .23f), new(0f, .34f), new(.29f, .23f), new(.27f, -.17f),
                        new(0f, -.37f), new(-.27f, -.17f), new(-.29f, .23f));
                    Sword(38f, .92f);
                    Sword(-38f, .92f);
                    break;
                case CapitalLayout.Activity.BossRaid:
                    // Helm, horns, cheek plates and the glowing visor.
                    Fill(shade, new(-.17f, .21f), new(-.38f, .26f), new(-.49f, .51f),
                        new(-.30f, .42f), new(-.20f, .37f), new(-.07f, .25f));
                    Fill(metal, new(.17f, .21f), new(.38f, .26f), new(.49f, .51f),
                        new(.30f, .42f), new(.20f, .37f), new(.07f, .25f));
                    Fill(shadow, new(-.34f, .23f), new(0f, .38f), new(.34f, .23f), new(.31f, -.12f),
                        new(.18f, -.30f), new(0f, -.42f), new(-.18f, -.30f), new(-.31f, -.12f));
                    Fill(shade, new(-.34f, .23f), new(0f, .38f), new(0f, .08f), new(-.28f, .03f));
                    Fill(metal, new(.34f, .23f), new(0f, .38f), new(0f, .08f), new(.28f, .03f));
                    Fill(ink, new(-.26f, .01f), new(-.05f, -.04f), new(-.15f, -.13f), new(-.25f, -.08f));
                    Fill(ink, new(.26f, .01f), new(.05f, -.04f), new(.15f, -.13f), new(.25f, -.08f));
                    Fill(highlight, new(-.25f, -.015f), new(-.095f, -.051f), new(-.189f, -.068f));
                    Fill(highlight, new(.25f, -.015f), new(.095f, -.051f), new(.189f, -.068f));
                    Gem(new(0f, .22f), .048f);
                    Path(new(-.15f, -.25f), new(0f, -.31f), new(.15f, -.25f));
                    break;
                case CapitalLayout.Activity.Challenge:
                    for (int slice = 0; slice < 12; slice++)
                    {
                        float start = Mathf.PI * (.2f + 1.28f * slice / 12f);
                        float end = start + Mathf.PI * 1.28f / 12f;
                        Vector2 moon = new(.05f, .24f);
                        Vector2 a = new(Mathf.Cos(start), Mathf.Sin(start));
                        Vector2 z = new(Mathf.Cos(end), Mathf.Sin(end));
                        Fill(metal, moon + a * .22f, moon + z * .22f, moon + z * .15f + Vector2.right * .035f,
                            moon + a * .15f + Vector2.right * .035f);
                    }
                    Fill(shade, new(-.50f, -.08f), new(-.34f, .01f), new(-.12f, .07f),
                        new(-.10f, -.06f), new(-.31f, -.11f), new(-.50f, -.21f));
                    Fill(shade, new(.50f, -.08f), new(.34f, .01f), new(.15f, .07f),
                        new(.10f, -.06f), new(.31f, -.11f), new(.50f, -.21f));
                    Path(new(-.50f, -.08f), new(-.34f, .01f), new(-.12f, .07f));
                    Path(new(.50f, -.08f), new(.34f, .01f), new(.15f, .07f));
                    Path(new(-.34f, .01f), new(-.34f, -.33f));
                    Path(new(.34f, .01f), new(.34f, -.33f));
                    Path(new(-.22f, -.31f), new(-.12f, -.34f), new(.02f, -.31f), new(.17f, -.34f), new(.24f, -.32f));
                    Spark(new(-.23f, .33f), .076f);
                    Spark(new(.24f, .20f), .048f);
                    break;
                case CapitalLayout.Activity.TowerDefense:
                    DefenseBadge();
                    break;
            }

            void DefenseBadge()
            {
                Color jade = new Color32(107, 215, 187, 232);
                Color deepJade = new Color32(29, 94, 88, 241);
                Color blue = new Color32(117, 168, 205, 224);
                Color deepBlue = new Color32(46, 72, 108, 239);
                Color gold = new Color32(251, 212, 137, 241);
                Color limestone = new Color32(242, 222, 172, 245);
                Color stoneSide = new Color32(151, 115, 76, 246);
                Color gate = new Color32(42, 47, 61, 252);

                Card(new(-.22f, .10f), 24f, blue, deepBlue);
                Card(new(.20f, .10f), -24f, jade, deepJade);

                // The keep sits in front of the cards with a lit face and a shaded return wall.
                Fill(gate, new(-.41f, -.40f), new(.36f, -.40f), new(.42f, -.30f), new(-.35f, -.30f));
                Fill(stoneSide, new(.22f, -.31f), new(.35f, -.24f), new(.35f, .09f), new(.22f, .025f));
                Fill(limestone, new(-.24f, -.31f), new(.22f, -.31f), new(.22f, .025f), new(-.24f, .025f));
                Fill(metal, new(-.29f, .024f), new(.25f, .024f), new(.25f, .15f), new(-.29f, .15f));
                Fill(stoneSide, new(.25f, .024f), new(.38f, .09f), new(.38f, .22f), new(.25f, .15f));
                Fill(gold, new(-.29f, .14f), new(-.29f, .28f), new(-.19f, .28f), new(-.19f, .14f));
                Fill(gold, new(-.07f, .14f), new(-.07f, .28f), new(.03f, .28f), new(.03f, .14f));
                Fill(gold, new(.15f, .14f), new(.15f, .28f), new(.25f, .28f), new(.25f, .14f));
                Fill(gate, new(-.087f, -.31f), new(.065f, -.31f), new(.065f, -.17f),
                    new(.037f, -.12f), new(-.011f, -.096f), new(-.059f, -.12f), new(-.087f, -.17f));
                Fill(stoneSide, new(-.22f, -.091f), new(-.12f, -.091f), new(-.12f, -.074f), new(-.22f, -.074f));
                Fill(stoneSide, new(.10f, -.165f), new(.21f, -.165f), new(.21f, -.148f), new(.10f, -.148f));
                Fill(stoneSide, new(-.21f, -.233f), new(-.116f, -.233f), new(-.116f, -.215f), new(-.21f, -.215f));
                Spark(new(.32f, .35f), .055f);

                void Card(Vector2 offset, float angle, Color trim, Color enamel)
                {
                    Vector2 AtCard(float x, float y) => offset +
                        FormCombatGeometry.Rotate(new Vector2(x, y), angle * Mathf.Deg2Rad);
                    Fill(trim, AtCard(-.18f, -.25f), AtCard(.18f, -.25f), AtCard(.18f, .25f), AtCard(-.18f, .25f));
                    Fill(enamel, AtCard(-.148f, -.216f), AtCard(.148f, -.216f), AtCard(.148f, .216f), AtCard(-.148f, .216f));
                    Fill(trim, AtCard(0f, .035f), AtCard(.073f, .125f), AtCard(0f, .195f), AtCard(-.073f, .125f));
                    Fill(trim, AtCard(-.112f, -.08f), AtCard(.112f, -.08f), AtCard(.112f, -.064f), AtCard(-.112f, -.064f));
                }
            }

            void Sword(float angle, float scale)
            {
                Vector2 P(float x, float y) => FormCombatGeometry.Rotate(new Vector2(x, y) * scale, angle * Mathf.Deg2Rad);
                Fill(glow, P(-.19f, -.17f), P(.19f, -.17f), P(.13f, .33f), P(0f, .66f), P(-.13f, .33f));
                Fill(shade, P(0f, -.18f), P(.114f, -.08f), P(.078f, .33f), P(0f, .59f));
                Fill(metal, P(0f, -.18f), P(0f, .59f), P(-.084f, .34f), P(-.12f, -.08f));
                Fill(ink, P(.037f, -.10f), P(.114f, -.08f), P(.078f, .33f), P(0f, .59f));
                Stroke(P(0f, -.095f), P(0f, .55f), .027f, highlight);
                Fill(shadow, P(-.046f, -.43f), P(.046f, -.43f), P(.046f, -.18f), P(-.046f, -.18f));
                for (int band = 0; band < 3; band++)
                {
                    float y = -.37f + band * .056f;
                    Stroke(P(-.034f, y), P(.035f, y + .028f), .015f, metal);
                }
                for (int side = -1; side <= 1; side += 2)
                {
                    Fill(ink, P(0f, -.225f), P(side * .145f, -.185f), P(side * .265f, -.10f), P(side * .205f, -.225f));
                    Stroke(P(side * .07f, -.185f), P(side * .233f, -.128f), .019f, highlight);
                }
                Gem(P(0f, -.19f), .062f);
                Gem(P(0f, -.43f), .048f);
            }

            void Orbit(Color tint, float radius, float width, float start, float end)
            {
                Vector2 Point(float degrees) => FormCombatGeometry.Rotate(Vector2.right * radius, degrees * Mathf.Deg2Rad);
                const int steps = 14;
                for (int step = 0; step < steps; step++)
                    Stroke(Point(Mathf.Lerp(start, end, step / (float)steps)),
                        Point(Mathf.Lerp(start, end, (step + 1f) / steps)), width, tint);
            }

            void Spark(Vector2 p, float radius)
            {
                Fill(glow, p - Vector2.right * radius * 1.25f, p + Vector2.up * radius * 1.8f,
                    p + Vector2.right * radius * 1.25f, p - Vector2.up * radius * 1.8f);
                Fill(highlight, p - Vector2.right * radius * .40f, p + Vector2.up * radius,
                    p + Vector2.right * radius * .40f, p - Vector2.up * radius);
            }
            void Fill(Color tint, params Vector2[] points)
            {
                for (int i = 2; i < points.Length; i++)
                    mesh.Triangle(World(emblem + points[0]), World(emblem + points[i - 1]), World(emblem + points[i]), tint);
            }
            void Path(params Vector2[] points)
            {
                for (int i = 1; i < points.Length; i++) Segment(emblem + points[i - 1], emblem + points[i], .057f);
            }
            void Gem(Vector2 p, float radius)
            {
                mesh.Quad(World(p + Vector2.left * radius), World(p + Vector2.up * radius * 1.4f),
                    World(p + Vector2.right * radius), World(p + Vector2.down * radius * 1.4f), ink);
            }
            void Segment(Vector2 a, Vector2 z, float width)
                => Stroke(a, z, width, ink);
            void Stroke(Vector2 a, Vector2 z, float width, Color tint)
            {
                Vector2 delta = z - a;
                Vector2 n = new Vector2(-delta.y, delta.x).normalized * (width * .5f);
                mesh.Quad(World(a - n), World(a + n), World(z + n), World(z - n), tint);
            }
            Vector3 World(Vector2 p) => origin + (right * p.x + vertical * p.y) * 1.85f;
        }
    }
}
