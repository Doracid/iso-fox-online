using UnityEngine;
using Sculpt = CapitalStatueSculpt;

internal static partial class CapitalStatues
{
    private enum Face { Scholar, Harvest, Traveler }

    private static void Harvest(Sculpt mesh, Color stone)
    {
        mesh.Drapery(stone, 14, 3.6f, new(.79f, .58f, .39f, .095f, -.10f), new(1.06f, .53f, .37f, .091f, -.10f),
            new(1.77f, .39f, .28f, .075f, -.04f), new(2.39f, .39f, .28f, .045f, .06f),
            new(2.70f, .32f, .25f, .040f, .04f), new(3.02f, .40f, .27f, .038f),
            new(3.28f, .45f, .24f, .026f, -.025f), new(3.43f, .18f, .16f, .006f, -.05f));
        mesh.Drapery(stone * .98f, 10, 3f, new(.82f, .56f, .38f, .064f, .015f, .060f), new(1.19f, .47f, .31f, .076f, .035f, .07f),
            new(1.82f, .38f, .25f, .066f, .08f, .065f), new(2.28f, .25f, .19f, .018f, .052f, .042f));
        DrapedBand(mesh, stone, new(-.40f, 3.36f, .15f), new(-.29f, 3.08f, .30f),
            new(.09f, 2.88f, .353f), new(.33f, 2.64f, .225f));
        mesh.Ellipsoid(new(-.05f, 3.434f, .017f), new(.154f, .224f, .131f), stone);
        Portrait(mesh, new(-.05f, 3.78f, .057f), .208f, .302f, .21f, stone, Face.Harvest, -8f, 10f);
        Crown(mesh, new(-.05f, 3.94f, .035f), stone);

        Vector3 grainHand = new(.49f, 2.48f, .48f), twigHand = new(-.49f, 2.69f, .47f);
        Sleeve(mesh, stone, new(.371f, 3.258f, .03f), new(.65f, 2.82f, .14f), grainHand, .20f);
        Sleeve(mesh, stone, new(-.407f, 3.24f, .005f), new(-.64f, 2.91f, .13f), twigHand, .17f);
        Hand(mesh, grainHand, stone, .93f, -21f);
        Hand(mesh, twigHand, stone, .86f, 84f);
        SeedBundle(mesh, grainHand + new Vector3(-.02f, -.25f, .052f), stone);
        BuddedBranch(mesh, twigHand + new Vector3(-.02f, .017f, .091f), new(-.45f, 3.28f, .62f), stone, 7);
        BuddedBranch(mesh, new(.15f, 2.94f, .354f), new(.24f, 3.23f, .276f), stone * .83f, 4);
        Vine(mesh, stone, -1, .98f);
        Vine(mesh, stone, 1, .75f);
    }

    private static void Guardian(Sculpt mesh, Color stone)
    {
        mesh.Drapery(stone * .91f, 11, 1.7f, new(.79f, .58f, .36f, .062f), new(1.24f, .565f, .35f, .072f),
            new(1.83f, .444f, .32f, .048f), new(2.32f, .44f, .28f, .040f), new(2.68f, .44f, .26f, .030f));
        Cape(mesh, stone * .86f, .66f, 3.57f, .96f, .20f, .23f);
        mesh.Drapery(stone, 8, .75f, new(2.34f, .433f, .29f, .026f), new(2.66f, .45f, .30f),
            new(2.82f, .49f, .375f), new(3.10f, .57f, .40f), new(3.32f, .626f, .335f),
            new(3.47f, .57f, .235f), new(3.60f, .24f, .165f));
        mesh.Ellipsoid(new(0f, 3.59f, .021f), new(.185f, .265f, .159f), stone);
        GuardianPortrait(mesh, new(.01f, 3.91f, .039f), stone);
        DrapedBand(mesh, stone * .95f, new(-.55f, 3.536f, .09f), new(-.30f, 3.49f, .304f),
            new(.16f, 3.42f, .367f), new(.53f, 3.51f, .131f));
        mesh.Ellipsoid(new(-.46f, 3.43f, .285f), new(.122f, .104f, .052f), stone * 1.04f);
        mesh.Curve(stone * .81f, .019f, new(-.33f, 2.78f, .343f), new(0f, 2.67f, .36f), new(.33f, 2.78f, .343f));
        GateRelief(mesh, new(0f, 2.98f, .401f), .41f, stone * .86f);
        Belt(mesh, stone, 2.45f, .44f, .29f, 0f);

        Vector3 shieldHand = new(.68f, 2.22f, .435f), swordHand = new(-.69f, 1.93f, .265f);
        Sleeve(mesh, stone * .94f, new(.503f, 3.43f, .036f), new(.79f, 2.82f, .062f), shieldHand, .238f);
        Sleeve(mesh, stone * .94f, new(-.523f, 3.41f, .025f), new(-.72f, 2.67f, .043f), swordHand, .234f);
        for (int band = 0; band < 3; band++)
        {
            float shift = band * .046f;
            mesh.Curve(stone * (1f - band * .021f), .028f,
                new(-.475f - shift, 3.465f - shift, .119f), new(-.591f - shift, 3.413f - shift, .208f),
                new(-.675f - shift, 3.289f - shift, .223f), new(-.733f - shift, 3.18f - shift, .126f));
        }
        Hand(mesh, shieldHand, stone, 1.15f, 17f);
        Hand(mesh, swordHand, stone, 1.10f, 5f);
        Shield(mesh, stone);
        RestingSword(mesh, swordHand, stone);
    }

    private static void Scholar(Sculpt mesh, Color stone)
    {
        mesh.Drapery(stone, 16, -1.6f, new(.79f, .56f, .40f, .082f, .04f), new(1.26f, .505f, .38f, .075f, .04f),
            new(1.90f, .39f, .30f, .065f, -.03f), new(2.50f, .37f, .31f, .048f, -.018f),
            new(3.12f, .44f, .28f, .036f, -.038f, .016f), new(3.28f, .23f, .17f, .009f, -.046f, .06f));
        Cape(mesh, stone * .91f, .52f, 3.25f, 2.09f, -.17f, .15f);
        DrapedBand(mesh, stone * .93f, new(-.43f, 3.19f, .121f), new(-.24f, 3.056f, .30f),
            new(.12f, 3.034f, .325f), new(.50f, 3.15f, .17f));
        Portrait(mesh, new(-.057f, 3.51f, .14f), .204f, .284f, .213f, stone, Face.Scholar, -10f, 13f);
        Belt(mesh, stone * .89f, 2.18f, .383f, .314f, -.029f);
        Star(mesh, new(.249f, 2.92f, .300f), .096f, stone * .79f);
        Star(mesh, new(-.12f, 1.15f, .397f), .073f, stone * .90f);

        Vector3 raised = new(.632f, 3.08f, .484f), scrollHand = new(-.484f, 2.43f, .520f);
        Sleeve(mesh, stone * .97f, new(.37f, 3.12f, .023f), new(.74f, 2.75f, .20f), raised, .21f);
        Sleeve(mesh, stone * .95f, new(-.40f, 3.10f, .019f), new(-.65f, 2.67f, .22f), scrollHand, .19f);
        Hand(mesh, raised, stone, .90f, -19f);
        Hand(mesh, scrollHand, stone, .94f, -84f);
        OilLamp(mesh, new(.69f, 2.72f, .59f), stone);
        Scroll(mesh, new(-.304f, 2.545f, .525f), .88f, .52f, stone, false);
    }

    private static void Traveler(Sculpt mesh, Color stone)
    {
        Vector3 stride = new(-.227f, .913f, .48f), resting = new(.235f, .907f, -.168f);
        Leg(mesh, stone, new(-.167f, 2.05f, .046f), new(-.222f, 1.43f, .25f), stride);
        Leg(mesh, stone * .91f, new(.22f, 2.044f, -.07f), new(.278f, 1.43f, -.147f), resting);
        mesh.Drapery(stone * .97f, 11, 4.4f, new(1.22f, .332f, .252f, .038f, .148f, -.118f),
            new(1.52f, .427f, .311f, .070f, .10f, -.029f), new(1.95f, .406f, .305f, .056f, -.03f),
            new(2.28f, .36f, .25f, .042f, -.057f), new(2.63f, .358f, .250f, .040f, -.04f),
            new(3.16f, .441f, .246f, .038f, -.085f, .034f), new(3.40f, .183f, .143f, .009f, -.10f, .06f));
        Cape(mesh, stone * .89f, .48f, 3.37f, 1.66f, .61f, .416f);
        DrapedBand(mesh, stone * 1.02f, new(-.357f, 3.28f, .154f), new(-.22f, 3.05f, .281f),
            new(.084f, 2.97f, .303f), new(.32f, 3.23f, .153f));
        mesh.Ellipsoid(new(-.093f, 3.407f, .039f), new(.144f, .221f, .123f), stone);
        Portrait(mesh, new(-.124f, 3.713f, .072f), .189f, .273f, .208f, stone, Face.Traveler, -9f, -4f);
        Belt(mesh, stone * .81f, 2.25f, .379f, .253f, -.053f);
        mesh.Ellipsoid(new(-.383f, 2.056f, .083f), new(.142f, .202f, .101f), stone * .87f, -9f);
        mesh.Curve(stone * .77f, .031f, new(-.391f, 2.10f, .171f), new(-.408f, 2.26f, .136f), new(-.278f, 2.29f, .177f));
        mesh.BeveledBox(new(.272f, 2.108f, .125f), new(.253f, .246f, .172f), stone * .93f, .047f);
        mesh.Curve(stone * .77f, .016f, new(.226f, 2.06f, .205f), new(.237f, 2.19f, .21f), new(.201f, 2.28f, .175f));

        Vector3 staffHand = new(.607f, 2.032f, .358f), mapHand = new(-.501f, 2.569f, .462f);
        Sleeve(mesh, stone, new(.309f, 3.23f, .055f), new(.472f, 2.69f, -.009f), staffHand, .168f);
        Sleeve(mesh, stone, new(-.472f, 3.18f, .055f), new(-.625f, 2.71f, .155f), mapHand, .158f);
        Hand(mesh, staffHand, stone, .92f, -4f);
        Hand(mesh, mapHand, stone, .84f, -81f);
        WalkingStaff(mesh, staffHand, stone);
        Scroll(mesh, new(-.383f, 2.68f, .472f), .75f, .54f, stone, true);
    }

    private static void Sleeve(Sculpt mesh, Color stone, Vector3 shoulder, Vector3 elbow, Vector3 hand, float size)
    {
        Vector3 root = new(shoulder.x * .72f, shoulder.y + .029f, shoulder.z - .029f);
        Vector3 cuff = Vector3.Lerp(elbow, hand, .73f), forearm = Vector3.Lerp(elbow, hand, .9f);
        mesh.Tube(stone, new[] { root, shoulder, Vector3.Lerp(shoulder, elbow, .44f), elbow, cuff, forearm },
            new[] { size * .39f, size * .83f, size * .92f, size * .75f, size * .61f, size * .54f }, 26, .91f);
        mesh.Tube(stone * 1.02f, new[] { cuff, forearm, hand }, new[] { size * .60f, size * .50f, .078f }, 18, .84f);
        for (int i = -1; i <= 1; i++)
        {
            Vector3 displacement = Vector3.right * (i * size * .32f) + Vector3.forward * (size * .70f);
            mesh.Tube(stone, new[] { Vector3.Lerp(shoulder, elbow, .19f) + displacement,
                elbow + displacement * .88f, Vector3.Lerp(elbow, cuff, .75f) + displacement * .61f },
                new[] { .003f, .0105f, .0025f }, 10);
        }
    }

    private static void Hand(Sculpt mesh, Vector3 palm, Color stone, float scale, float tilt)
    {
        Quaternion rotation = Quaternion.AngleAxis(tilt, Vector3.forward);
        mesh.Ellipsoid(palm + rotation * new Vector3(0f, -.017f, 0f), new Vector3(.083f, .122f, .056f) * scale, stone, tilt, 12, 17);
        for (int finger = 0; finger < 4; finger++)
        {
            float offset = (finger - 1.5f) * .032f;
            float tip = .131f + Mathf.Sin((finger + 1) * .68f) * .020f;
            mesh.Tube(stone, new[] { Point(offset, -.055f, .020f), Point(offset, -.113f, .047f),
                Point(offset * .93f, -tip, .045f), Point(offset * .91f, -tip - .008f, .035f) },
                new[] { .020f * scale, .018f * scale, .014f * scale, .005f * scale }, 12);
        }
        mesh.Curve(stone, .028f * scale, Point(-.049f, .032f, .024f), Point(-.095f, -.016f, .06f), Point(-.071f, -.071f, .076f));

        Vector3 Point(float x, float y, float z) => palm + rotation * (new Vector3(x, y, z) * scale);
    }

    private static void Leg(Sculpt mesh, Color stone, Vector3 hip, Vector3 knee, Vector3 ankle)
    {
        mesh.Tube(stone, new[] { hip, Vector3.Lerp(hip, knee, .46f), knee, Vector3.Lerp(knee, ankle, .38f), ankle },
            new[] { .195f, .167f, .115f, .118f, .072f });
        mesh.Ellipsoid(ankle + new Vector3(0f, -.014f, .018f), new(.095f, .104f, .116f), stone);
        mesh.Ellipsoid(ankle + new Vector3(0f, -.055f, .115f), new(.112f, .060f, .181f), stone);
        mesh.Curve(stone * .89f, .012f, ankle + new Vector3(-.089f, -.029f, .124f),
            ankle + new Vector3(0f, .009f, .143f), ankle + new Vector3(.09f, -.027f, .162f));
        for (int toe = 0; toe < 4; toe++)
        {
            float x = -.054f + toe * .031f;
            mesh.Curve(stone * .79f, .0038f, ankle + new Vector3(x, -.029f, .259f - toe * .008f),
                ankle + new Vector3(x + .001f, -.036f, .274f - toe * .009f));
        }
    }

    private static void DrapedBand(Sculpt mesh, Color stone, Vector3 from, Vector3 middleA, Vector3 middleB, Vector3 to)
    {
        const int along = 26, across = 24;
        mesh.Surface(along, across, false, (row, col) =>
        {
            float t = row / (float)along, s = col / (float)across * 2f - 1f;
            float m = 1f - t;
            Vector3 p = m * m * m * from + 3f * m * m * t * middleA + 3f * m * t * t * middleB + t * t * t * to;
            Vector3 tangent = m * m * (middleA - from) + 2f * m * t * (middleB - middleA) + t * t * (to - middleB);
            var normal = new Vector3(-tangent.y, tangent.x, 0f).normalized;
            float width = .068f + Mathf.Sin(t * Mathf.PI) * .075f;
            float fold = Mathf.Cos((s * 2.45f + .17f * Mathf.Sin(t * Mathf.PI)) * Mathf.PI) * .019f;
            Vector3 point = p + normal * (s * width) + Vector3.forward * (.012f + fold * (1f - s * s));
            return (point, stone * (.97f + fold * 1.4f));
        });
    }

    private static void Cape(Sculpt mesh, Color stone, float upper, float shoulder, float hem, float swing, float lift)
    {
        const int rows = 34, cols = 42;
        mesh.Surface(rows, cols, false, (r, c) =>
        {
            float t = r / (float)rows, x = c / (float)cols * 2f - 1f;
            float extent = upper * (.74f + .59f * t);
            float wave = Mathf.Sin(x * 18f + t * 3.6f) * (.019f + t * .084f);
            float y = Mathf.Lerp(shoulder, hem, t) + x * x * (-.19f + lift * t) + Mathf.Sin(x * 5.2f) * t * .10f;
            float z = -.32f + x * x * .43f - lift * t + wave;
            return (new Vector3(x * extent + swing * t * t, y, z), stone * (.95f + wave * .74f));
        });
    }

    private static void Belt(Sculpt mesh, Color stone, float height, float width, float depth, float x)
    {
        var loop = new Vector3[23];
        for (int i = 0; i < loop.Length; i++)
        {
            float a = i / (loop.Length - 1f) * Mathf.PI * 2f;
            loop[i] = new Vector3(x + Mathf.Sin(a) * width, height + Mathf.Sin(a + .6f) * .034f, Mathf.Cos(a) * depth);
        }
        mesh.Curve(stone, .022f, loop);
        mesh.BeveledBox(new(x, height + .009f, depth + .025f), new(.137f, .103f, .035f), stone * 1.02f, .017f);
    }
}
