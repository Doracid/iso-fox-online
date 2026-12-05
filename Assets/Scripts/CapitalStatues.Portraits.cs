using UnityEngine;
using Sculpt = CapitalStatueSculpt;

internal static partial class CapitalStatues
{
    private static void Portrait(Sculpt mesh, Vector3 center, float width, float height, float depth,
        Color stone, Face face, float yaw, float pitch)
    {
        const int rings = 48, sides = 84;
        Quaternion pose = Quaternion.Euler(pitch, yaw, 0f);
        bool scholar = face == Face.Scholar;
        float jawShape = face switch { Face.Scholar => .036f, Face.Harvest => -.12f, _ => -.058f };
        float smile = face switch { Face.Harvest => .17f, Face.Traveler => .26f, _ => .025f };
        float browHeight = scholar ? .094f : .056f;
        mesh.Surface(rings, sides, true, (row, side) =>
        {
            float y = Mathf.Lerp(-.998f, .998f, row / (float)rings);
            float angle = side * Mathf.PI * 2f / sides;
            float x = Mathf.Sin(angle) * WidthAt(y);
            float front = Mathf.Cos(angle);
            float z = front >= 0f ? Mathf.Lerp(front * Mathf.Sqrt(1f - y * y), FacialDepth(x, y), Mathf.SmoothStep(0f, 1f, front * 2.8f))
                : front * Mathf.Sqrt(1f - y * y) * 1.04f - .04f;
            float eye = Bell((Mathf.Abs(x) - .42f) / .21f) * Bell((y - Eyelid(x)) / .044f);
            float mouth = Bell(x / .31f) * Bell((y + .468f - MouthCurve(x)) / .028f);
            float shade = 1f - Mathf.Max(0f, front) * (eye * .102f + mouth * .100f);
            return (At(x, y, z), stone * shade);
        });

        for (int side = -1; side <= 1; side += 2)
        {
            Vector3 ear = At(side * .905f, -.13f, -.014f);
            mesh.Ellipsoid(ear, new(.031f, .065f, .035f), stone * .96f, side * -13f, 12, 15);
            mesh.Curve(stone * .87f, .003f, At(side * .958f, -.235f, .116f),
                At(side * .972f, -.140f, .112f), At(side * .931f, -.020f, .123f));
            if (scholar)
                for (int wrinkle = 0; wrinkle < 2; wrinkle++)
                {
                    float offset = wrinkle * .06f;
                    mesh.Curve(stone * .87f, .0025f, Front(side * .57f, .110f - offset, .001f),
                        Front(side * .65f, .084f - offset, .002f), Front(side * .73f, .061f - offset, .001f));
                }
        }

        if (scholar)
        {
            const int beardRows = 31, beardColumns = 40;
            mesh.Surface(beardRows, beardColumns, false, (row, column) =>
            {
                float t = row / (float)beardRows;
                float s = 1f - column * 2f / beardColumns;
                float spread = Mathf.Lerp(.61f, .34f, t);
                float start = Mathf.Lerp(-.53f, -.27f, s * s);
                float finish = -2.16f + .39f * s * s;
                float y = Mathf.Lerp(start, finish, t);
                float ridge = Mathf.Cos(s * 24f + 3.8f * t + Mathf.Sin(s * 7f) * .45f);
                float natural = FacialDepth(s * spread, Mathf.Clamp(y, -.83f, -.24f));
                float lift = (1f - s * s) * .31f * Mathf.Sin(t * Mathf.PI * .81f);
                float falling = t * (.57f + .19f * (1f - s * s));
                float z = natural + lift + falling + ridge * .049f * Mathf.Sin(t * Mathf.PI);
                return (At(s * spread + .045f * t * t, y, z), stone * (.96f + ridge * .028f));
            });
            for (int side = -1; side <= 1; side += 2)
                mesh.Tube(stone * .99f, new[] { Front(side * .064f, -.378f, .002f), Front(side * .17f, -.399f, .011f),
                    Front(side * .279f, -.457f, .015f), Front(side * .40f, -.548f, .004f) }, new[] { .005f, .0123f, .0104f, .001f }, 13);
        }

        Hair();

        void Hair()
        {
            bool longHair = face == Face.Harvest || scholar;
            bool traveler = face == Face.Traveler;
            float bottom = longHair ? -1.16f : face == Face.Traveler ? -.58f : -.37f;
            mesh.Surface(24, 74, true, (row, side) =>
            {
                float t = row / 24f, angle = side * Mathf.PI * 2f / 74f;
                float front = Mathf.Cos(angle);
                float hairline = scholar ? .64f : .53f;
                float hem = Mathf.Lerp(bottom, hairline, Mathf.SmoothStep(0f, 1f, (front + .04f) * 1.45f));
                hem += .065f * Mathf.Sin(angle * 4f + .5f);
                float y = Mathf.Lerp(hem, 1.06f, t);
                float rib = .035f * Mathf.Cos(angle * 19f + t * 4.2f + Mathf.Cos(angle * 4f));
                float shape = WidthAt(Mathf.Clamp(y, -.59f, .998f)) * 1.033f;
                float radius = (shape + rib + (traveler ? .083f : .052f))
                    * Mathf.Lerp(1f, .025f, Mathf.SmoothStep(0f, 1f, (t - .88f) / .12f));
                float fall = Mathf.Clamp01((-y - .14f) * 1.01f);
                float x = Mathf.Sin(angle) * radius * (1f + fall * .18f) + (traveler ? fall * .31f : 0f);
                float z = front * radius * 1.015f - .045f - fall * .36f;
                return (At(x, y, z), stone * (.93f + rib * 1.06f));
            });

            if (traveler)
            {
                for (int i = -2; i <= 2; i++)
                {
                    float x = i * .186f;
                    mesh.Tube(stone * 1.02f, new[] { At(x - .221f, .68f, .702f), At(x - .124f, .846f, .655f),
                        At(x + .049f, .92f + .085f * Mathf.Cos(i * 1.67f), .41f), At(x + .151f, .84f, .186f),
                        At(x + .153f, .71f, -.083f) }, new[] { .005f, .024f, .036f, .028f, .006f }, 15, .85f);
                }
            }
            if (!longHair) return;
            for (int side = -1; side <= 1; side += 2)
            for (int strand = 0; strand < 5; strand++)
            {
                float z = -.59f + strand * .195f;
                float x = side * (.80f - strand * .043f);
                mesh.Tube(stone * (.94f + .018f * strand), new[] { At(x * .83f, .43f, z + .055f), At(x * 1.04f, -.24f, z),
                    At(x * .91f, -.94f, z - .34f), At(x * 1.25f, -1.53f - .16f * Mathf.Cos(strand), z - .52f) },
                    new[] { .019f, .029f, .026f, .005f }, 14, .80f);
            }
        }

        Vector3 At(float x, float y, float z) => center + pose * new Vector3(width * x, height * y, depth * z);
        Vector3 Front(float x, float y, float raise) => At(x, y, FacialDepth(x, y) + raise / depth);
        float WidthAt(float y)
        {
            float outline = Mathf.Sqrt(Mathf.Max(.001f, 1f - y * y));
            float cheeks = Bell((y + .18f) / .40f) * .072f;
            float jaw = Bell((y + .57f) / .24f) * jawShape;
            return outline * (.95f + cheeks + jaw);
        }
        float MouthCurve(float x) => smile * x * x;
        float Eyelid(float x) => (scholar ? .173f : .145f) + .013f * Mathf.Cos((Mathf.Abs(x) - .42f) * 11f);
        float FacialDepth(float x, float y)
        {
            float absolute = Mathf.Abs(x);
            float outline = Mathf.Sqrt(Mathf.Max(.001f, 1f - y * y));
            float nx = Mathf.Clamp(x / WidthAt(y), -.998f, .998f);
            float skull = Mathf.Sqrt(1f - nx * nx) * outline;
            float socket = Bell((absolute - .42f) / .24f) * Bell((y - .177f) / .155f) * .105f;
            float lids = Bell((absolute - .42f) / .21f) * (.058f * Bell((y - Eyelid(x) - .03f) / .077f)
                - .043f * Bell((y - Eyelid(x)) / .026f));
            float brow = Bell((absolute - .40f) / .28f) * Bell((y - .31f) / .115f) * browHeight;
            float nose = Bell(x / .164f) * (Bell((y + .14f) / .125f) * .23f + Bell((y - .070f) / .292f) * .164f);
            float nostrils = Bell((absolute - .153f) / .063f) * Bell((y + .235f) / .066f) * .056f;
            float cheeks = Bell((absolute - .53f) / .31f) * Bell((y + .11f) / .24f) * .081f;
            float lips = Bell(x / .29f) * (Bell((y + .424f) / .060f) * .058f + Bell((y + .531f) / .063f) * .068f);
            float chin = Bell(x / .45f) * Bell((y + .719f) / .166f) * .116f;
            return skull - socket + brow + lids + nose + nostrils + cheeks + lips + chin;
        }
    }

    private static void Crown(Sculpt mesh, Vector3 center, Color stone)
    {
        var circlet = new Vector3[25];
        for (int i = 0; i < circlet.Length; i++)
        {
            float a = i * Mathf.PI * 2f / (circlet.Length - 1);
            circlet[i] = center + new Vector3(Mathf.Sin(a) * .218f, Mathf.Cos(a) * -.032f, Mathf.Cos(a) * .209f);
        }
        mesh.Curve(stone * .84f, .014f, circlet);
        for (int i = -5; i <= 5; i++)
        {
            float a = i * .29f;
            var root = center + new Vector3(Mathf.Sin(a) * .219f, -.014f, Mathf.Cos(a) * .222f);
            var leaf = root + new Vector3(.052f * Mathf.Cos(a), .076f + .045f * Mathf.Cos(a), -.050f * Mathf.Sin(a));
            mesh.Leaf(root, leaf, .026f, stone * 1.06f, stone * .87f);
            if (i % 3 == 0)
                Blossom(mesh, root + new Vector3(-.022f, .043f, .020f), .035f, stone);
            else
                mesh.Ellipsoid(root + new Vector3(.021f, .064f, .018f), new(.023f, .046f, .016f), stone * 1.05f, 23f, 9, 12);
        }
    }

    private static float Bell(float x) => Mathf.Exp(-x * x);
}
