using UnityEngine;
using Sculpt = CapitalStatueSculpt;

internal static partial class CapitalStatues
{
    private static void SeedBundle(Sculpt mesh, Vector3 foot, Color stone, float scale = 1f)
    {
        for (int i = 0; i < 7; i++)
        {
            float fan = (i - 3) * .083f;
            Vector3 top = foot + new Vector3(.075f + fan, 1.14f - Mathf.Abs(i - 3) * .091f, .152f + Mathf.Sin(i * 1.3f) * .067f) * scale;
            Vector3 start = foot + new Vector3(fan * .29f, 0f, Mathf.Sin(i) * .043f) * scale;
            mesh.Curve(stone * .88f, .012f * scale, start, Vector3.Lerp(start, top, .53f), top);
            for (int knot = 0; knot < 5; knot++)
            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 kernel = top + new Vector3(side * (.017f + .004f * knot), -knot * .044f - .019f, .009f) * scale;
                mesh.Ellipsoid(kernel, new Vector3(.018f, .037f, .012f) * scale, stone * (1.07f - knot * .019f), side * -27f, 9, 12);
            }
            mesh.Curve(stone * 1.03f, .005f * scale, top, top + new Vector3(fan * .065f, .111f, -.02f) * scale);
        }
        mesh.Curve(stone * .81f, .023f * scale, foot + new Vector3(-.087f, .253f, .06f) * scale,
            foot + new Vector3(.01f, .263f, .081f) * scale, foot + new Vector3(.081f, .27f, .064f) * scale);
    }

    private static void BuddedBranch(Sculpt mesh, Vector3 root, Vector3 tip, Color stone, int leaves)
    {
        Vector3 bend = Vector3.Lerp(root, tip, .49f) + Vector3.left * .069f;
        mesh.Tube(stone * .88f, new[] { root, bend, tip }, new[] { .014f, .011f, .004f }, 10);
        for (int i = 0; i < leaves; i++)
        {
            float t = .25f + i * .70f / leaves;
            Vector3 p = Vector3.Lerp(Vector3.Lerp(root, bend, t), Vector3.Lerp(bend, tip, t), t);
            float side = i % 2 == 0 ? 1f : -1f;
            Vector3 end = p + new Vector3(side * (.105f - i * .006f), .087f + i * .005f, .025f);
            mesh.Leaf(p, end, .033f, stone * 1.03f, stone * .87f);
        }
        mesh.Ellipsoid(tip, new(.022f, .038f, .019f), stone * 1.07f, 19f, 9, 11);
    }

    private static void Vine(Sculpt mesh, Color stone, int side, float lift)
    {
        var points = new Vector3[13];
        for (int i = 0; i < points.Length; i++)
        {
            float t = i / (points.Length - 1f);
            float x = side * (.62f - t * .30f) + .095f * Mathf.Sin(t * 9.4f + side);
            float y = .22f + t * 1.61f * lift;
            float z = Mathf.Lerp(.788f, .354f, Mathf.SmoothStep(0f, 1f, t * 1.45f));
            points[i] = new Vector3(x, y, z);
            if (i % 2 == 1)
            {
                float s = i % 4 == 1 ? -1f : 1f;
                mesh.Leaf(points[i], points[i] + new Vector3(s * .159f, .082f, .033f), .040f, stone, stone * .76f);
            }
            if (i is 4 or 9) Blossom(mesh, points[i] + new Vector3(.054f, .04f, .022f), .068f, stone);
        }
        mesh.Curve(stone * .80f, .018f, points);
    }

    private static void Blossom(Sculpt mesh, Vector3 center, float radius, Color stone)
    {
        mesh.Ellipsoid(center + Vector3.forward * .01f, Vector3.one * (radius * .28f), stone * .89f, rings: 8, sides: 10);
        for (int petal = 0; petal < 5; petal++)
        {
            float a = petal * Mathf.PI * .40f;
            Vector3 offset = new(Mathf.Sin(a) * radius * .58f, Mathf.Cos(a) * radius * .58f, .004f);
            mesh.Ellipsoid(center + offset, new Vector3(.34f, .51f, .18f) * radius, stone * 1.06f,
                -a * Mathf.Rad2Deg, 8, 10);
        }
    }

    private static void Shield(Sculpt mesh, Color stone)
    {
        const int rows = 42, across = 30;
        Vector3[] left = new Vector3[rows + 1], right = new Vector3[rows + 1];
        mesh.Surface(rows, across, false, (row, col) =>
        {
            float t = row / (float)rows, u = col / (float)across * 2f - 1f;
            Vector3 p = Point(t, u, 0f);
            if (col == 0) left[row] = p;
            if (col == across) right[row] = p;
            float edge = Mathf.Abs(u) > .89f || t < .05f || t > .94f ? 1.06f : .91f;
            return (p, stone * edge);
        });
        mesh.Surface(rows, across, false, (row, col) =>
        {
            float t = row / (float)rows, u = 1f - col / (float)across * 2f;
            return (Point(t, u, -.094f), stone * .72f);
        });
        for (int i = 0; i < rows; i++)
        {
            Vector3 setback = Vector3.back * .094f;
            mesh.Quad(left[i], left[i + 1], left[i + 1] + setback, left[i] + setback, stone * .84f);
            mesh.Quad(right[i] + setback, right[i + 1] + setback, right[i + 1], right[i], stone * .84f);
        }
        AddEdge(-1); AddEdge(1);
        mesh.Curve(stone * 1.07f, .025f, Point(1f, -1f, .008f), Point(1f, -.54f, .008f), Point(1f, 0f, .008f),
            Point(1f, .52f, .008f), Point(1f, 1f, .008f));
        for (int i = 1; i < 7; i++)
        {
            float t = i / 7f;
            foreach (float side in new[] { -.82f, .82f })
                mesh.Ellipsoid(Point(t, side, .012f), new(.032f, .032f, .017f), stone * 1.08f, rings: 9, sides: 12);
        }
        Vector3 emblem = Point(.63f, 0f, .022f);
        GateRelief(mesh, emblem, .56f, stone * 1.04f);
        mesh.Curve(stone * .71f, .012f, Point(.31f, -.65f, .014f), Point(.272f, -.28f, .018f),
            Point(.252f, 0f, .018f), Point(.272f, .29f, .018f), Point(.31f, .65f, .014f));

        void AddEdge(int sign)
        {
            var path = new Vector3[15];
            for (int i = 0; i < path.Length; i++) path[i] = Point(i / (path.Length - 1f), sign * .968f, .013f);
            mesh.Curve(stone * 1.055f, .027f, path);
        }

        static Vector3 Point(float t, float u, float lift)
        {
            float width = Mathf.Lerp(.105f, .434f, Mathf.SmoothStep(0f, 1f, t * 2.05f));
            float crown = Mathf.SmoothStep(0f, 1f, (t - .85f) / .15f) * (.092f * (1f - u * u) + .066f);
            return new Vector3(.55f + .083f * t + width * u, .81f + 1.97f * t + crown,
                .443f + (1f - u * u) * .178f + lift + t * .09f);
        }
    }

    private static void RestingSword(Sculpt mesh, Vector3 hand, Color stone)
    {
        Vector3 crossguard = hand + new Vector3(-.02f, -.12f, .065f);
        Vector3 tip = new(-.875f, .81f, .335f);
        Vector3 shoulder = Vector3.Lerp(crossguard, tip, .145f);
        Vector3 left = shoulder + Vector3.left * .072f, right = shoulder + Vector3.right * .072f;
        Vector3 ridge = shoulder + Vector3.forward * .029f;
        mesh.Triangle(left, tip, ridge, stone * 1.11f);
        mesh.Triangle(ridge, tip, right, stone * .83f);
        mesh.Quad(crossguard + Vector3.left * .06f, left, ridge, crossguard + Vector3.forward * .026f, stone);
        mesh.Quad(crossguard + Vector3.forward * .026f, ridge, right, crossguard + Vector3.right * .06f, stone * .89f);
        mesh.Triangle(shoulder + Vector3.back * .025f, tip, left, stone * .92f);
        mesh.Triangle(right, tip, shoulder + Vector3.back * .025f, stone * .97f);
        mesh.Curve(stone * .82f, .032f, crossguard + Vector3.left * .138f + Vector3.down * .025f,
            crossguard, crossguard + Vector3.right * .138f + Vector3.down * .025f);
        mesh.Curve(stone * .78f, .041f, crossguard, hand + new Vector3(0f, .148f, .075f));
        mesh.Ellipsoid(hand + new Vector3(0f, .151f, .075f), new(.068f, .067f, .056f), stone * .96f);
    }

    private static void OilLamp(Sculpt mesh, Vector3 center, Color stone)
    {
        mesh.Ellipsoid(center + Vector3.down * .17f, new(.196f, .063f, .153f), stone * .91f);
        mesh.Ellipsoid(center + Vector3.forward * .107f + Vector3.down * .125f, new(.076f, .042f, .112f), stone);
        mesh.Ellipsoid(center + Vector3.up * .158f, new(.168f, .037f, .145f), stone * .95f);
        for (int i = 0; i < 7; i++)
        {
            float a = i * Mathf.PI * 2f / 7f;
            Vector3 rim = new(Mathf.Sin(a) * .153f, 0f, Mathf.Cos(a) * .132f);
            mesh.Curve(stone * .9f, .017f, center + rim + Vector3.down * .154f,
                center + rim * .83f + Vector3.up * .011f, center + rim * .93f + Vector3.up * .154f);
            mesh.Curve(stone * 1.05f, .009f, center + rim + Vector3.down * .091f,
                center + rim * .90f + new Vector3(.020f, -.018f, .008f), center + rim * .81f + new Vector3(-.016f, .032f, .020f));
        }
        Color carvedFlame = new Color32(255, 234, 190, 255);
        mesh.Drapery(carvedFlame, 5, 2.8f,
            new(center.y - .14f, .043f, .041f, .005f, center.x, center.z),
            new(center.y - .063f, .057f, .052f, .008f, center.x, center.z),
            new(center.y + .037f, .031f, .032f, .005f, center.x - .012f, center.z),
            new(center.y + .115f, .002f, .003f, 0f, center.x + .028f, center.z));
        mesh.Curve(stone * .91f, .018f, center + new Vector3(-.102f, .158f, 0f), center + new Vector3(-.112f, .246f, 0f),
            center + new Vector3(-.06f, .337f, -.029f), center + new Vector3(.047f, .342f, -.041f),
            center + new Vector3(.104f, .248f, -.015f), center + new Vector3(.102f, .157f, 0f));
    }

    private static void Scroll(Sculpt mesh, Vector3 center, float width, float height, Color stone, bool map)
    {
        Color face = stone * 1.075f;
        mesh.Surface(15, 34, false, (row, col) => (Sheet(col / 17f - 1f, row / 7.5f - 1f, 0f), face));
        mesh.Surface(15, 34, false, (row, col) => (Sheet(1f - col / 17f, row / 7.5f - 1f, -.039f), stone * .79f));
        foreach (int side in new[] { -1, 1 })
        {
            mesh.Curve(stone * .89f, .026f, Sheet(side, -1.06f, -.006f), Sheet(side, 0f, -.006f), Sheet(side, 1.05f, -.006f));
            mesh.Curve(face, .016f, Sheet(-1f, side, .003f), Sheet(-.52f, side, .003f), Sheet(0f, side, .003f),
                Sheet(.54f, side, .003f), Sheet(1f, side, .003f));
        }
        Color ink = stone * .69f;
        if (map)
        {
            mesh.Curve(ink, .009f, Sheet(-.82f, -.66f, .007f), Sheet(-.58f, -.21f, .009f), Sheet(-.33f, -.24f, .008f),
                Sheet(-.15f, .26f, .009f), Sheet(.23f, .21f, .010f), Sheet(.38f, .57f, .011f), Sheet(.8f, .71f, .010f));
            for (int i = 0; i < 3; i++)
            {
                float x = -.65f + .26f * i;
                mesh.Curve(ink, .007f, Sheet(x - .105f, .46f, .006f), Sheet(x, .80f, .010f), Sheet(x + .119f, .51f, .007f));
            }
            mesh.Curve(ink, .007f, Sheet(.09f, -.74f, .006f), Sheet(.28f, -.58f, .009f), Sheet(.45f, -.62f, .008f),
                Sheet(.55f, -.33f, .011f), Sheet(.83f, -.23f, .009f));
        }
        else
        {
            Star(mesh, Sheet(-.47f, .27f, .012f), .044f, ink);
            Star(mesh, Sheet(.38f, .40f, .013f), .052f, ink);
            Star(mesh, Sheet(.62f, -.34f, .012f), .028f, ink);
            Orbit(-.39f, .1f, .37f, .54f);
            Orbit(.39f, .02f, .31f, .52f);
            mesh.Curve(ink, .006f, Sheet(.09f, -.56f, .01f), Sheet(.32f, -.23f, .012f),
                Sheet(.49f, -.34f, .013f), Sheet(.68f, .33f, .012f));
        }

        void Orbit(float x, float y, float a, float b)
        {
            var points = new Vector3[21];
            for (int i = 0; i < points.Length; i++)
            {
                float theta = i * Mathf.PI * 2f / (points.Length - 1);
                points[i] = Sheet(x + a * Mathf.Cos(theta), y + b * Mathf.Sin(theta), .009f);
            }
            mesh.Curve(ink, .0055f, points);
        }

        Vector3 Sheet(float u, float v, float lift)
        {
            float curl = Mathf.Pow(Mathf.Abs(u), 5f) * .086f;
            return center + new Vector3(u * width * .5f, v * height * .5f + curl * .4f,
                -.173f * v + curl + .022f * Mathf.Cos(u * 5f) + lift);
        }
    }

    private static void WalkingStaff(Sculpt mesh, Vector3 hand, Color stone)
    {
        Vector3 foot = new(.758f, .80f, .357f);
        Vector3 end = hand + new Vector3(.018f, 1.07f, -.027f);
        mesh.Tube(stone * .92f, new[] { foot, hand + Vector3.forward * .05f, end }, new[] { .039f, .046f, .044f }, 18);
        mesh.Ellipsoid(end, new(.063f, .077f, .061f), stone * 1.03f);
        var spiral = new Vector3[26];
        for (int i = 0; i < spiral.Length; i++)
        {
            float t = i / (spiral.Length - 1f), a = i * .57f;
            Vector3 offset = new(Mathf.Sin(a) * .05f, -t * .42f, Mathf.Cos(a) * .053f);
            spiral[i] = end + offset;
        }
        mesh.Curve(stone * .71f, .009f, spiral);
    }

    private static void GateRelief(Sculpt mesh, Vector3 center, float scale, Color stone)
    {
        mesh.BeveledBox(center + new Vector3(0f, -.10f, 0f) * scale, new Vector3(.93f, .20f, .11f) * scale, stone * .94f, .013f * scale);
        for (int side = -1; side <= 1; side += 2)
        {
            mesh.BeveledBox(center + new Vector3(side * .355f, .04f, .044f) * scale,
                new Vector3(.23f, .37f, .13f) * scale, stone, .017f * scale);
            for (int crenel = -1; crenel <= 1; crenel++)
                mesh.BeveledBox(center + new Vector3(side * .355f + crenel * .071f, .245f, .039f) * scale,
                    new Vector3(.053f, .09f, .102f) * scale, stone * 1.04f, .009f * scale);
        }
        mesh.Curve(stone * 1.05f, .033f * scale, center + new Vector3(-.18f, -.205f, .066f) * scale,
            center + new Vector3(-.18f, .012f, .066f) * scale, center + new Vector3(0f, .163f, .081f) * scale,
            center + new Vector3(.18f, .012f, .066f) * scale, center + new Vector3(.18f, -.205f, .066f) * scale);
    }

    private static void Star(Sculpt mesh, Vector3 p, float radius, Color stone)
    {
        for (int i = 0; i < 8; i++)
        {
            float a = i * Mathf.PI * .25f;
            var d = new Vector3(Mathf.Sin(a), Mathf.Cos(a), 0f);
            var side = new Vector3(-d.y, d.x, 0f);
            mesh.Triangle(p - side * radius * .16f, p + side * radius * .16f,
                p + d * (i % 2 == 0 ? radius : radius * .50f) + Vector3.forward * .006f, stone * (i % 2 == 0 ? 1f : .78f));
        }
    }

}
