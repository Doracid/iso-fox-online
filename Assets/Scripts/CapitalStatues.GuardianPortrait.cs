using UnityEngine;
using Sculpt = CapitalStatueSculpt;

internal static partial class CapitalStatues
{
    private static void GuardianPortrait(Sculpt mesh, Vector3 center, Color stone)
    {
        const int rings = 144, sides = 192;
        Quaternion pose = Quaternion.Euler(0f, 2f, 0f);

        // Carve the expression into the head so the eyelids, lips and beard share its surface and normals.
        mesh.Surface(rings, sides, true, (row, side) =>
        {
            float y = Mathf.Lerp(-.9999f, .9999f, row / (float)rings);
            float angle = side * Mathf.PI * 2f / sides;
            float front = Mathf.Cos(angle);
            float radial = Mathf.Sqrt(1f - y * y);
            float jawWidth = .13f * Bell((y + .57f) / .26f);
            float x = Mathf.Sin(angle) * radial * (1f + jawWidth);
            float z = front * radial;
            float relief = Ease(front, .04f, .57f);
            var face = CarveGuardianFace(x, y);
            z += face.Depth * relief;

            float hairline = Mathf.Lerp(-.38f, .69f, Ease(front, -.39f, .93f));
            hairline -= .084f * Bell((front - .74f) / .17f);
            float hair = Ease(y - hairline, -.025f, .195f);
            float sweep = angle + (y - hairline) * (1.35f + .55f * Mathf.Sin(angle));
            float locks = Mathf.Cos(sweep * 14f + .65f * Mathf.Sin(angle * 4f));
            float grooves = Mathf.Cos(sweep * 39f);
            float volume = (.075f + locks * .020f + grooves * .004f) * hair * radial;
            x += Mathf.Sin(angle) * volume;
            z += front * volume;
            y += hair * locks * .022f * Ease(y, .52f, .93f) * radial;
            float tint = 1f - face.Shade * relief - hair * (.063f - locks * .020f - grooves * .010f);
            return (Point(x, y, z), stone * tint);
        });

        Ear(1);
        Ear(-1);

        Vector3 Point(float x, float y, float z) => center + pose * new Vector3(x * .237f, y * .304f, z * .219f);

        void Ear(int side)
        {
            // An oval with a carven helix, concha and lobe, blending into the temple at its edge.
            mesh.Surface(18, 36, true, (row, column) =>
            {
                float radius = row / 18f;
                float angle = side * column * Mathf.PI * 2f / 36f;
                float y = radius * Mathf.Sin(angle);
                float z = radius * Mathf.Cos(angle);
                float helix = Bell((radius - .77f) / .13f) * (.039f + y * .018f);
                float concha = Bell((z + .10f) / .43f) * Bell((y + .13f) / .49f);
                float tragus = Bell((z - .34f) / .18f) * Bell((y + .04f) / .25f);
                float x = (1f - radius * radius) * .145f + helix - concha * .051f + tragus * .035f;
                return (Point(side * (.957f + x), -.015f + y * .235f, -.126f + z * .186f - y * .068f),
                    stone * (.975f - concha * .103f));
            });
        }
    }

    private static (float Depth, float Shade) CarveGuardianFace(float x, float y)
    {
        float lateral = Mathf.Abs(x);

        // The upper lid is heavier and flatter than the lower one. Both eyes look ahead.
        float eyeX = (lateral - .402f) / .233f;
        float eyeArc = Mathf.Pow(Mathf.Max(0f, 1f - eyeX * eyeX), .77f);
        float eyeLine = .149f + eyeX * .010f + x * .013f;
        float upperLid = eyeLine + eyeArc * .064f;
        float lowerLid = eyeLine - eyeArc * .049f;
        float aperture = Ease(y, lowerLid - .016f, lowerLid + .019f)
            * (1f - Ease(y, upperLid - .019f, upperLid + .012f)) * eyeArc;
        float upperRim = Bell((y - upperLid - .008f) / .028f) * eyeArc;
        float lowerRim = Bell((y - lowerLid + .011f) / .024f) * eyeArc;
        float lidCrease = Bell((y - upperLid - .050f) / .020f) * eyeArc;
        float socket = Bell((lateral - .406f) / .252f) * Bell((y - .166f) / .137f);
        float irisRadius = new Vector2((lateral - .403f) / .086f, (y - .165f) / .075f).magnitude;
        float iris = Bell((irisRadius - .88f) / .23f) * aperture;
        float pupil = Bell(irisRadius / .45f) * aperture;
        float corner = Bell((lateral - .157f) / .043f) * Bell((y - .175f) / .044f);
        float eyes = -.136f * socket + .078f * aperture + .047f * upperRim + .022f * lowerRim
            - .021f * lidCrease - .013f * iris - .018f * pupil - .038f * corner;

        float browLine = .296f + .066f * Ease(lateral, .19f, .48f) - .033f * Ease(lateral, .49f, .73f);
        float brow = Bell((lateral - .37f) / .286f) * Bell((y - browLine) / .112f);
        float browEdge = Bell((lateral - .378f) / .25f) * Bell((y - browLine + .031f) / .041f);
        float browCrease = Bell((lateral - .078f - (y - .33f) * .16f) / .023f) * Bell((y - .44f) / .103f);
        float forehead = .107f * brow + .031f * browEdge - .020f * browCrease;

        float bridgeWidth = Mathf.Lerp(.139f, .084f, Ease(y, -.21f, .28f));
        float bridge = Bell(x / bridgeWidth) * Bell((y - .017f) / .321f);
        float tip = Bell((x - .008f) / .134f) * Bell((y + .194f) / .101f);
        float wing = Bell((lateral - .129f) / .082f) * Bell((y + .236f) / .069f);
        float nostril = Bell((lateral - .117f) / .041f) * Bell((y + .263f + (lateral - .117f) * .20f) / .026f);
        float septum = Bell(x / .039f) * Bell((y + .262f) / .047f);
        float nose = .241f * bridge + .234f * tip + .088f * wing - .064f * nostril + .048f * septum;

        float cheek = Bell((lateral - .595f) / .230f) * Bell((y + .080f - (lateral - .47f) * .32f) / .182f);
        float hollow = Bell((lateral - .640f) / .241f) * Bell((y + .343f - (lateral - .59f) * .26f) / .149f);
        float foldX = .169f + Mathf.Clamp01((-y - .266f) / .26f) * .219f;
        float fold = Bell((lateral - foldX) / .047f) * Bell((y + .385f) / .103f);
        float jaw = Bell((lateral - .54f) / .28f) * Bell((y + .635f) / .22f);
        float planes = .138f * cheek - .092f * hollow - .033f * fold + .081f * jaw;

        float mouthLine = -.466f + .013f * Bell((lateral - .086f) / .084f) - .010f * Ease(lateral, .14f, .365f) + x * .017f;
        float lipWidth = Bell(x / .275f) * (1f - Ease(lateral, .264f, .368f));
        float upperLip = Bell((y - mouthLine - .031f) / .029f) * lipWidth;
        float lowerLip = Bell((y - mouthLine + .047f) / .052f) * lipWidth;
        float seal = Bell((y - mouthLine) / .017f) * lipWidth;
        float lipCorner = Bell((lateral - .303f) / .056f) * Bell((y - mouthLine + .007f) / .027f);
        float philtrum = Bell(x / .049f) * Bell((y + .366f) / .064f);
        float chin = Bell(x / .405f) * Bell((y + .731f) / .131f);
        float chinFold = Bell(x / .254f) * Bell((y + .611f) / .043f);
        float mouth = .065f * upperLip + .082f * lowerLip - .024f * seal - .029f * lipCorner
            - .021f * philtrum + .156f * chin - .037f * chinFold;

        float beardLine = -.612f + .309f * Ease(lateral, .28f, .83f);
        float beard = (1f - Ease(y, beardLine - .057f, beardLine + .045f)) * Ease(y, -.982f, -.830f);
        float whiskers = Bell((y + .398f + lateral * .16f) / .054f) * Bell((lateral - .138f) / .14f)
            * Ease(lateral, .026f, .079f) * (1f - Ease(lateral, .266f, .34f));
        float strands = Mathf.Cos(x * 74f + y * 19f * x + Mathf.Cos(y * 22f) * .76f);
        float stubble = beard * (.023f + .0025f * strands) + whiskers * (.012f + .002f * strands);

        float shade = .090f * socket + .112f * iris + .190f * pupil + .067f * lidCrease + .099f * nostril
            + .081f * seal + .077f * lipCorner + .020f * browCrease + .048f * fold
            + beard * (.047f + strands * .012f) + whiskers * .047f;
        return (eyes + forehead + nose + planes + mouth + stubble, shade);
    }

    private static float Ease(float value, float start, float end) => Mathf.SmoothStep(0f, 1f, (value - start) / (end - start));
}
