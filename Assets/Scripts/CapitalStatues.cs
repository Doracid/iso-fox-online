using UnityEngine;

internal static partial class CapitalStatues
{
    // The four placements follow the existing north-west, north-east, south-east and south-west plinths.
    internal static readonly string[] Names =
    {
        "智慧之神-伊瑟尔", "守望之神-阿尔德", "丰饶之神-瑟瑞恩", "旅途之神-维兰"
    };

    private const float PlinthWidth = 1.83f, PlinthDepth = 1.58f;
    internal static Quaternion Rotation(int index)
        => Quaternion.LookRotation(-(Vector3)CapitalLayout.Statues[index], Vector3.back);

    internal static Mesh Build(int index)
    {
        var mesh = new CapitalStatueSculpt();
        Color stone = index switch
        {
            0 => new Color32(223, 221, 212, 255),
            1 => new Color32(220, 217, 209, 255),
            2 => new Color32(236, 228, 209, 255),
            _ => new Color32(229, 223, 207, 255)
        };
        Pedestal(mesh, index, stone);
        switch (index)
        {
            case 0: Scholar(mesh, stone); break;
            case 1: Guardian(mesh, stone); break;
            case 2: Harvest(mesh, stone); break;
            default: Traveler(mesh, stone); break;
        }
        return mesh.Build(Names[index]);
    }

    internal static void AddColliders(GameObject root, PhysicsMaterial2D material)
    {
        for (int i = 0; i < CapitalLayout.Statues.Length; i++)
        {
            Quaternion pose = Rotation(i);
            Vector2 position = CapitalLayout.Statues[i];
            var solid = root.AddComponent<PolygonCollider2D>();
            float x = PlinthWidth * .5f, z = PlinthDepth * .5f, trim = .045f;
            solid.points = new[]
            {
                Point(-x + trim, z), Point(x - trim, z), Point(x, z - trim), Point(x, -z + trim),
                Point(x - trim, -z), Point(-x + trim, -z), Point(-x, -z + trim), Point(-x, z - trim)
            };
            solid.sharedMaterial = material;

            Vector2 Point(float lateral, float forward) => position + (Vector2)(pose * new Vector3(lateral, 0f, forward));
        }
    }

    internal static void CastShadows(MapGeometry shadows)
    {
        for (int i = 0; i < CapitalLayout.Statues.Length; i++)
            shadows.PrismShadow(CapitalLayout.Centered(CapitalLayout.Statues[i], 1.67f, 1.48f), i == 1 ? 3.91f : 3.7f, .29f);
    }

    private static void Pedestal(CapitalStatueSculpt mesh, int index, Color stone)
    {
        mesh.BeveledBox(new(0f, .091f, 0f), new(PlinthWidth, .183f, PlinthDepth), stone * .87f, .075f);
        mesh.BeveledBox(new(0f, .410f, 0f), new(1.62f, .49f, 1.42f), stone * .94f, .070f);
        mesh.BeveledBox(new(0f, .666f, 0f), new(1.68f, .116f, 1.46f), stone * .97f, .043f);
        mesh.BeveledBox(new(0f, .753f, 0f), new(1.79f, .087f, 1.54f), stone, .039f);
        mesh.Curve(stone * .97f, .0095f, new(-.65f, .217f, .714f), new(0f, .217f, .714f), new(.65f, .217f, .714f));
        mesh.Curve(stone * .97f, .0095f, new(-.65f, .474f, .714f), new(0f, .474f, .714f), new(.65f, .474f, .714f));
        Color relief = stone * .99f;
        switch (index)
        {
            case 0:
                mesh.Curve(relief, .013f, new(-.60f, .271f, .724f), new(-.46f, .284f, .73f),
                    new(-.35f, .249f, .727f), new(-.235f, .285f, .73f), new(-.11f, .271f, .724f));
                mesh.Curve(relief, .013f, new(-.60f, .271f, .724f), new(-.60f, .386f, .724f),
                    new(-.46f, .387f, .73f), new(-.35f, .363f, .727f), new(-.235f, .387f, .73f),
                    new(-.11f, .387f, .724f), new(-.11f, .271f, .724f));
                Star(mesh, new(.045f, .348f, .731f), .079f, relief);
                Star(mesh, new(.217f, .375f, .731f), .046f, relief);
                mesh.Leaf(new(.25f, .264f, .728f), new(.51f, .406f, .733f), .037f, relief, stone * .87f);
                mesh.BeveledBox(new(.525f, .304f, .721f), new(.106f, .102f, .036f), relief, .012f);
                break;
            case 1:
                GateRelief(mesh, new(0f, .312f, .767f), .37f, relief);
                for (int row = 0; row < 2; row++)
                for (int block = -3; block <= 3; block++)
                {
                    if (Mathf.Abs(block) < 2) continue;
                    float shift = row % 2 * .041f;
                    mesh.BeveledBox(new(block * .17f + shift, .262f + row * .071f, .758f), new(.155f, .052f, .041f), relief, .012f);
                }
                break;
            case 2:
                SeedBundle(mesh, new(-.49f, .233f, .782f), relief, .146f);
                SeedBundle(mesh, new(-.02f, .233f, .782f), relief, .132f);
                Blossom(mesh, new(.375f, .326f, .779f), .070f, relief);
                mesh.Curve(relief, .013f, new(-.65f, .248f, .769f), new(-.28f, .236f, .773f),
                    new(.19f, .268f, .783f), new(.51f, .282f, .775f));
                for (int i = 0; i < 3; i++)
                    mesh.Ellipsoid(new(.53f + i * .043f, .33f - i * .033f, .773f), new(.028f, .032f, .021f), relief, rings: 9, sides: 11);
                break;
            default:
                for (int i = 0; i < 3; i++)
                {
                    float x = -.58f + i * .122f;
                    mesh.Curve(relief, .011f, new(x - .073f, .283f, .776f), new(x, .387f, .784f), new(x + .062f, .286f, .776f));
                }
                mesh.Curve(relief, .016f, new(-.32f, .246f, .775f), new(-.10f, .241f, .778f),
                    new(.065f, .325f, .785f), new(.26f, .33f, .777f), new(.37f, .244f, .775f));
                mesh.Curve(relief, .0125f, new(.408f, .282f, .779f), new(.476f, .255f, .779f), new(.591f, .251f, .779f), new(.653f, .285f, .779f));
                mesh.Triangle(new(.53f, .286f, .783f), new(.597f, .286f, .783f), new(.54f, .385f, .786f), relief);
                break;
        }
    }
}
