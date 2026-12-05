using UnityEngine;

internal static partial class CapitalScenery
{
    private static void CityLibrary(MapGeometry floor, MapGeometry mesh, MapGeometry shadows)
    {
        Rect hall = CapitalLayout.Library;
        Rect steps = CapitalLayout.LibrarySteps;
        Vector2 center = hall.center;
        Color limestone = new Color32(209, 196, 168, 255);
        Color trim = new Color32(230, 216, 184, 255);
        Color enamel = new Color32(54, 90, 91, 255);
        Color clay = new Color32(144, 87, 63, 255);
        const float podium = .51f, cornice = 4.38f, roofRise = 1.32f;

        Rect court = Rect.MinMaxRect(hall.xMin - .55f, steps.yMin - 1.38f, hall.xMax + .55f, hall.yMax + .46f);
        Pave(floor, court, .046f, Color.Lerp(Slate, limestone, .38f), .88f);
        for (int side = -1; side <= 1; side += 2)
        {
            Vector2 edge = new(center.x + side * 4.84f, (court.yMin + steps.yMin) * .5f);
            floor.Tile(CapitalLayout.Centered(edge, .095f, steps.yMin - court.yMin), .032f, limestone);
        }

        for (int step = 0; step < 3; step++)
        {
            Rect tread = Rect.MinMaxRect(steps.xMin, steps.yMin + step * .37f, steps.xMax, steps.yMax);
            mesh.Prism(tread, step * podium / 3f, (step + 1) * podium / 3f, trim, limestone * .83f, limestone * .81f);
        }
        Block(mesh, center, hall.width, hall.height, 0f, .20f, Slate);
        Block(mesh, center, hall.width, hall.height, .20f, podium, limestone);

        Rect readingHall = Rect.MinMaxRect(hall.xMin + .27f, hall.yMin + 2.03f, hall.xMax - .27f, hall.yMax - .32f);
        Block(mesh, readingHall.center, readingHall.width, readingHall.height, podium, 3.98f, limestone);
        Block(mesh, readingHall.center, readingHall.width + .04f, readingHall.height + .04f, podium, .78f, trim);
        for (int course = 0; course < 4; course++)
        {
            float height = 1.03f + course * .69f;
            Block(mesh, readingHall.center, readingHall.width + .028f, readingHall.height + .028f, height, height + .028f, limestone * .72f);
        }

        for (int pillar = 0; pillar < 6; pillar++)
        {
            float x = Mathf.Lerp(hall.xMin + .82f, hall.xMax - .82f, pillar / 5f);
            if (pillar is 2 or 3) x += pillar == 2 ? -.13f : .13f;
            LibraryColumn(mesh, new(x, hall.yMin + .65f), trim, limestone);
        }
        for (int side = -1; side <= 1; side += 2)
        {
            float x = center.x + side * 3.55f;
            Window(mesh, new(x, readingHall.yMin - .024f), .81f, 1.86f, false);
            Window(mesh, new(x, readingHall.yMin - .024f), .81f, 2.59f, false);
            for (int bay = 0; bay < 3; bay++)
            {
                float y = readingHall.yMin + 1f + bay * 1.37f;
                float wall = side < 0 ? readingHall.xMin : readingHall.xMax;
                Window(mesh, new(wall + side * .024f, y), .69f, 1.65f, true, opposite: side > 0);
                Window(mesh, new(wall + side * .024f, y), .69f, 2.38f, true, opposite: side > 0);
            }
        }

        Vector2 door = new(center.x, readingHall.yMin - .035f);
        Panel(mesh, door, 2.42f, podium, 3.06f, trim);
        Panel(mesh, door + Vector2.down * .02f, 2.08f, podium, 2.85f, Basalt * .59f);
        Panel(mesh, door + Vector2.down * .033f, 1.87f, podium + .09f, 2.79f, Timber * .92f);
        for (int plank = -4; plank <= 4; plank++)
        {
            Vector2 detail = door + new Vector2(plank * .205f, -.049f);
            Panel(mesh, detail, plank == 0 ? .039f : .016f, podium + .12f, 2.75f, Timber * .68f);
        }
        for (int side = -1; side <= 1; side += 2)
            Panel(mesh, door + new Vector2(side * .158f, -.068f), .055f, 1.44f, 1.57f, Bronze);

        Block(mesh, center, hall.width, hall.height, 3.69f, 3.88f, trim);
        Block(mesh, center, hall.width, hall.height, 3.88f, 4.18f, enamel);
        Block(mesh, center, hall.width + .1f, hall.height + .1f, 4.18f, cornice, trim);
        for (int tile = 0; tile < 19; tile++)
        {
            float x = hall.xMin + .47f + tile * .597f, y = hall.yMin - .022f;
            Panel(mesh, new(x - .105f, y), .236f, 4.065f, 4.102f, Bronze);
            Panel(mesh, new(x - .205f, y), .036f, 3.956f, 4.065f, Bronze);
            Panel(mesh, new(x + .085f, y), .55f, 3.927f, 3.958f, Bronze);
            Panel(mesh, new(x + .336f, y), .036f, 3.956f, 4.065f, Bronze);
        }

        GabledRoof(mesh, hall, cornice, roofRise, clay, limestone);
        float pedimentY = hall.yMin - .20f;
        mesh.Triangle(At(new(hall.xMin - .195f, pedimentY), cornice), At(new(hall.xMax + .195f, pedimentY), cornice),
            At(new(center.x, pedimentY), cornice + roofRise + .025f), trim);
        pedimentY -= .012f;
        mesh.Triangle(At(new(hall.xMin + .84f, pedimentY), cornice + .17f), At(new(hall.xMax - .84f, pedimentY), cornice + .17f),
            At(new(center.x, pedimentY), cornice + roofRise - .19f), Color.Lerp(enamel, limestone, .29f));
        BookRelief(mesh, new(center.x, pedimentY - .018f), cornice + .49f, trim);
        shadows.PrismShadow(hall, cornice + roofRise, .36f);
        shadows.PrismShadow(steps, podium * .83f, .23f);
    }

    private static void LibraryColumn(MapGeometry mesh, Vector2 point, Color stone, Color baseStone)
    {
        Block(mesh, point, .73f, .73f, .51f, .62f, baseStone);
        Column(mesh, point, .343f, .62f, .69f, stone, 18);
        Facet(mesh, point, .319f, .69f, .79f, baseStone, 18, .293f);
        const int flutes = 14, sections = flutes * 4;
        for (int section = 0; section < sections; section++)
        {
            float a = section * Mathf.PI * 2f / sections, b = (section + 1) * Mathf.PI * 2f / sections;
            float lowA = .294f - Flute(a), lowB = .294f - Flute(b);
            float tint = .89f + .12f * Mathf.Cos((a + b) * .5f + 2.15f) - (Flute(a) + Flute(b)) * 1.4f;
            mesh.Quad(Polar(point, lowA, a, .78f), Polar(point, lowB, b, .78f),
                Polar(point, lowB - .056f, b, 3.46f), Polar(point, lowA - .056f, a, 3.46f), stone * tint);
        }
        Column(mesh, point, .260f, 3.45f, 3.51f, baseStone, 18);
        Column(mesh, point, .293f, 3.51f, 3.58f, stone, 18);
        Block(mesh, point, .80f, .60f, 3.575f, 3.70f, stone);
        for (int side = -1; side <= 1; side += 2)
        {
            Vector2 curl = new(point.x + side * .252f, point.y - .314f);
            for (int segment = 0; segment < 20; segment++)
            {
                float a = segment / 20f, b = (segment + 1) / 20f;
                mesh.Quad(Spiral(a, -.019f), Spiral(a, .019f), Spiral(b, .019f), Spiral(b, -.019f), stone * .86f);
            }

            Vector3 Spiral(float t, float thickness)
            {
                float angle = t * Mathf.PI * 3.2f;
                float radius = Mathf.Lerp(.143f, .021f, t) + thickness;
                return At(curl + Vector2.right * (side * Mathf.Cos(angle) * radius), 3.59f + Mathf.Sin(angle) * radius);
            }
        }

        static float Flute(float angle) => (.5f - .5f * Mathf.Cos(angle * flutes)) * .032f;
    }

    private static void BookRelief(MapGeometry mesh, Vector2 center, float height, Color stone)
    {
        for (int side = -1; side <= 1; side += 2)
        {
            Vector2 edge = center + Vector2.right * (side * .56f);
            mesh.Quad(At(center, height + .105f), At(edge, height + .19f), At(edge, height - .105f), At(center, height - .19f), stone);
            for (int leaf = 0; leaf < 2; leaf++)
            {
                Vector2 spine = center + new Vector2(side * .11f, -.005f);
                Vector2 margin = edge + new Vector2(-side * .092f, -.005f);
                float h = height + leaf * .091f - .05f;
                mesh.Quad(At(spine, h), At(margin, h + .065f), At(margin, h + .083f), At(spine, h + .017f), stone * .78f);
            }
        }
    }
}
