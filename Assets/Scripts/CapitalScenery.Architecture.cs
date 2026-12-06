using UnityEngine;

internal static partial class CapitalScenery
{
    private static readonly Color[] Roofs =
    {
        new Color32(66, 105, 94, 255), new Color32(114, 65, 53, 255),
        new Color32(137, 103, 58, 255), new Color32(64, 83, 110, 255),
        new Color32(146, 87, 65, 255), new Color32(91, 82, 112, 255)
    };

    private static readonly Color[] Walls =
    {
        new Color32(175, 167, 142, 255), new Color32(155, 113, 88, 255),
        new Color32(111, 140, 139, 255), new Color32(182, 145, 92, 255),
        new Color32(128, 146, 117, 255), new Color32(104, 120, 132, 255)
    };

    private static void House(MapGeometry mesh, MapGeometry shadows, Rect area, int index, int business,
        Vector2? streetFront = null, bool mainStreet = false)
    {
        int levels = (index % 3 + index / 3) % 3;
        if (mainStreet) levels = Mathf.Max(levels, 1);
        Rect footprint = area;
        Vector2 center = area.center;
        int firstVertex = mesh.VertexCount;
        area = HouseFacingDown(footprint, streetFront ?? Vector2.down);
        float wall = 1.73f + levels * .98f + Pattern(index * 7 + 3) * .24f + (business > 0 ? .25f : 0f);
        int palette = (index % 9 * 5 + index / 9 * 11) % Roofs.Length;
        Color stone = Color.Lerp(Walls[palette], Marble, Pattern(index + 49) * .22f);
        Color roof = Roofs[(palette + index / 3) % Roofs.Length];
        float roofLift = .81f + Pattern(index * 3) * .99f;
        int roofKind = (index + index / 7) % 8;
        if (business == 0) ResidentialRoof(mesh, area, wall, ref roofLift, roof, stone, roofKind);
        else MarketRoof(mesh, area, wall, business, ref stone);
        // The cornice closes the wall; do not cap the body at the same height.
        Block(mesh, center, area.width, area.height, 0f, wall - .18f, stone);
        Block(mesh, center, area.width + .1f, area.height + .1f, 0f, .26f, Basalt);
        Block(mesh, center, area.width + .09f, area.height + .09f, wall - .18f, wall, Timber);
        float front = area.yMin - .018f;
        float left = area.xMin - .018f;
        float back = area.yMax + .018f;
        float right = area.xMax + .018f;
        for (int side = -1; side <= 1; side += 2)
        {
            Block(mesh, new(center.x + side * (area.width * .5f - .16f), front), .12f, .12f, .23f, wall, Timber);
            Block(mesh, new(left, center.y + side * (area.height * .5f - .16f)), .12f, .12f, .23f, wall, Timber);
        }

        Panel(mesh, new(center.x, front), .59f, .13f, 1.24f, Timber);
        for (int level = 0; level <= levels; level++)
        {
            float sill = .83f + level * .98f;
            if (level > 0)
                Block(mesh, center, area.width + .05f, area.height + .05f, sill - .31f, sill - .24f, Timber);
            Window(mesh, new(center.x - area.width * .26f, front), .52f, sill, false, breathing: business == 0);
            Window(mesh, new(center.x + area.width * .26f, front), .52f, sill, false, breathing: business == 0);
            Window(mesh, new(left, center.y - area.height * .22f), .58f, sill, true, breathing: business == 0);
            if (levels > 0 || index % 2 == 0)
                Window(mesh, new(left, center.y + area.height * .22f), .47f, sill, true, breathing: business == 0);
            if (streetFront.HasValue)
            {
                Window(mesh, new(center.x - area.width * .23f, back), .51f, sill, false, opposite: true, breathing: business == 0);
                Window(mesh, new(center.x + area.width * .23f, back), .51f, sill, false, opposite: true, breathing: business == 0);
                Window(mesh, new(right, center.y - area.height * .21f), .55f, sill, true, opposite: true, breathing: business == 0);
                if (level > 0)
                    Window(mesh, new(right, center.y + area.height * .21f), .47f, sill, true, opposite: true, breathing: business == 0);
            }
        }

        if (business == 0 && roofKind < 4 && index % 3 != 1)
        {
            var chimney = new Vector2(center.x + area.width * .25f, center.y + area.height * .23f);
            Block(mesh, chimney, .43f, .43f, wall + .18f, wall + 1.83f, Basalt);
            Block(mesh, chimney, .55f, .55f, wall + 1.83f, wall + 2.04f, stone);
            Block(mesh, chimney, .28f, .28f, wall + 2.04f, wall + 2.045f, Timber * .55f);
        }
        if (business > 0)
            Shopfront(mesh, area, business);
        if (HouseFrontPlanter(area, index, business) is Rect planter)
        {
            if (business > 0) ShopDisplay(mesh, planter, business);
            else FlowerBed(mesh, planter, index);
        }
        if (streetFront.HasValue && streetFront.Value != Vector2.down)
            mesh.RotateAbout(firstVertex, center, Vector2.SignedAngle(Vector2.down, streetFront.Value));
        shadows.PrismShadow(footprint, wall + roofLift * .72f, .31f);
    }

    private static void WitchCottage(MapGeometry mesh, MapGeometry shadows)
    {
        Rect area = CapitalLayout.CottageFootprint;
        Vector2 center = area.center;
        Color plaster = new Color32(113, 143, 129, 255);
        Color slateRoof = new Color32(67, 90, 108, 255);
        const float eaves = 2.64f;
        Block(mesh, center, area.width, area.height, 0f, eaves, plaster);
        Block(mesh, center, area.width + .11f, area.height + .11f, 0f, .37f, Basalt);
        Block(mesh, center, area.width + .14f, area.height + .14f, eaves - .2f, eaves, Timber);
        GabledRoof(mesh, area, eaves, 1.75f, slateRoof, plaster);

        float facade = area.xMin - .023f;
        var door = new Vector2(facade, CapitalLayout.CottageDoor.y);
        var stoop = new Vector2(facade - .14f, door.y);
        Block(mesh, stoop, .34f, 1.34f, 0f, .11f, Slate);
        Block(mesh, door + Vector2.left * .009f, .064f, 1.08f, .11f, 1.97f, Timber);
        for (int plank = -2; plank <= 2; plank++)
            Block(mesh, door + new Vector2(-.048f, plank * .16f), .025f, .144f, .18f, 1.82f,
                Color.Lerp(Timber, Bronze, .16f + .12f * Pattern(plank + 9)));
        Block(mesh, door + new Vector2(-.069f, -.26f), .065f, .08f, 1.02f, 1.10f, Bronze);
        Window(mesh, new(facade, center.y + .77f), .59f, 1.07f, true);
        Window(mesh, new(center.x - .79f, area.yMin - .023f), .62f, 1.02f, false);
        Window(mesh, new(center.x + .74f, area.yMin - .023f), .66f, 1.08f, false);
        for (int side = -1; side <= 1; side += 2)
        {
            Block(mesh, new(center.x + side * 1.52f, area.yMin - .02f), .14f, .14f, .33f, eaves, Timber);
            Block(mesh, new(facade, center.y + side * 1.33f), .14f, .14f, .33f, eaves, Timber);
        }

        var sign = new Vector2(facade - .10f, door.y);
        Block(mesh, sign, .084f, .6f, 1.99f, 2.39f, Timber);
        for (int i = 0; i < 12; i++)
        {
            float a = -1.15f + i * 4.35f / 12f, b = -1.15f + (i + 1) * 4.35f / 12f;
            mesh.Quad(Moon(a, .152f), Moon(b, .152f), Moon(b, .09f), Moon(a, .09f), Amber);
        }
        Vector2 chimney = center + new Vector2(.79f, .76f);
        Block(mesh, chimney, .49f, .57f, 3.07f, 4.51f, Basalt);
        Block(mesh, chimney, .61f, .69f, 4.42f, 4.59f, Slate);
        Block(mesh, chimney, .31f, .39f, 4.59f, 4.60f, Basalt * .58f);
        shadows.PrismShadow(area, 4.25f, .37f);

        Vector3 Moon(float angle, float radius) => new(sign.x - .047f, sign.y + radius * Mathf.Cos(angle),
            -2.18f - radius * Mathf.Sin(angle));
    }

    private static void Shopfront(MapGeometry mesh, Rect area, int kind)
    {
        // Keep the common house silhouette; identify each trade by its goods and projecting sign.
        Color cloth = ValleyMarket.Shops[kind].Accent;
        float left = area.xMin + .26f, right = area.xMax - .26f, y = area.yMin;
        for (int stripe = 0; stripe < 8; stripe++)
        {
            float a = Mathf.Lerp(left, right, stripe / 8f), b = Mathf.Lerp(left, right, (stripe + 1) / 8f);
            Color tint = stripe % 2 == 0 ? cloth : Color.Lerp(cloth, Marble, .58f);
            mesh.Quad(new(a, y, -1.96f), new(b, y, -1.96f),
                new(b, y - .72f, -1.65f), new(a, y - .72f, -1.65f), tint);
            mesh.Quad(new(a, y - .72f, -1.65f), new(b, y - .72f, -1.65f),
                new(b, y - .72f, -1.48f), new(a, y - .72f, -1.48f), tint * .87f);
        }
        Vector2 sign = new(area.center.x, y - .043f);
        Panel(mesh, sign, .73f, 2.02f, 2.45f, Timber);
        Panel(mesh, sign + Vector2.down * .024f, .49f, 2.12f, 2.35f, Bronze);
    }

    private static Rect HouseFacingDown(Rect footprint, Vector2 front)
        => front.x == 0f ? footprint : CapitalLayout.Centered(footprint.center, footprint.height, footprint.width);

    private static Rect? HouseFrontPlanter(Rect facingDown, int index, int business)
    {
        if (business > 0)
            return CapitalLayout.Centered(new(facingDown.xMax - .72f, facingDown.yMin - .37f), .72f, .53f);
        if (index % 4 == 2)
            return FlowerBedFootprint(new(facingDown.center.x + .66f, facingDown.yMin - .368f));
        return null;
    }

    private static void ShopDisplay(MapGeometry mesh, Rect display, int kind)
    {
        Vector2 c = display.center;
        switch (kind)
        {
            case 1: // Brick bake stand and three split loaves.
                Block(mesh,c,.76f,.55f,0,.55f,new Color32(154,91,65,255));
                for(int i=-1;i<=1;i++) { var p=c+Vector2.right*i*.22f; Column(mesh,p,.105f,.55f,.70f,Amber,8); Block(mesh,p,.035f,.14f,.70f,.714f,Marble); }
                break;
            case 2: // Waisted anvil, projecting horn and hammer.
                Block(mesh,c,.51f,.40f,0,.43f,Timber); Block(mesh,c,.42f,.36f,.43f,.52f,Slate);
                Block(mesh,c,.23f,.24f,.52f,.69f,Basalt); Block(mesh,c,.70f,.35f,.69f,.83f,Slate);
                Block(mesh,c+Vector2.left*.37f,.2f,.18f,.72f,.80f,Slate); Block(mesh,c,.08f,.39f,.83f,.88f,Timber);Block(mesh,c+Vector2.up*.12f,.22f,.12f,.86f,.97f,Basalt);break;
            case 3: // Suspended drying bundles and planted clay pots.
                for(int i=-1;i<=1;i++) { var p=c+Vector2.right*i*.23f;Column(mesh,p,.11f,0,.28f,Bronze,7);Column(mesh,p,.13f,.25f,.50f,Moss,6);Column(mesh,p,.035f,1.04f,1.59f,Timber,4);Column(mesh,p,.09f,.95f,1.23f,Moss,6); } break;
            default: // Strapped freight boxes and rolled maps.
                Block(mesh,c,.74f,.52f,0,.44f,Timber);Block(mesh,c,.09f,.54f,0,.45f,Bronze);
                Block(mesh,c+Vector2.left*.13f,.42f,.40f,.45f,.76f,Bronze);for(int i=0;i<2;i++)Column(mesh,c+new Vector2(.20f,i*.12f),.064f,.45f,.85f+i*.10f,Marble,8);break;
        }
    }

    private static void GabledRoof(MapGeometry mesh, Rect area, float eaves, float lift, Color roof, Color stone)
    {
        Vector2 c = area.center;
        float left = area.xMin - .19f, right = area.xMax + .19f;
        float south = area.yMin - .19f, north = area.yMax + .19f;
        float peak = eaves + lift;
        mesh.Triangle(new(area.xMin, area.yMin, -eaves), new(area.xMax, area.yMin, -eaves),
            new(c.x, area.yMin, -peak), stone * 1.04f);
        mesh.Triangle(new(area.xMin, area.yMax, -eaves), new(area.xMax, area.yMax, -eaves),
            new(c.x, area.yMax, -peak), stone * .77f);
        for (int side = -1; side <= 1; side += 2)
        {
            float edge = side < 0 ? left : right;
            Color face = roof * (side < 0 ? 1.07f : .77f);
            for (int row = 0; row < 7; row++)
            {
                float a = row / 7f, b = (row + 1) / 7f;
                float x0 = Mathf.Lerp(edge, c.x, a), x1 = Mathf.Lerp(edge, c.x, b);
                float z0 = -Mathf.Lerp(eaves, peak, a), z1 = -Mathf.Lerp(eaves, peak, b);
                // Make the tile seam part of the slope, not a second face laid over it.
                float seam = Mathf.Min(.018f / Mathf.Abs(x1-x0), .18f);
                float xs = Mathf.Lerp(x0,x1,seam), zs = Mathf.Lerp(z0,z1,seam);
                mesh.Quad(new(x0,south,z0),new(xs,south,zs),new(xs,north,zs),new(x0,north,z0),face*.76f);
                for (int tile = 0; tile < 9; tile++)
                {
                    float y0 = Mathf.Lerp(south, north, tile / 9f);
                    float y1 = Mathf.Lerp(south, north, (tile + 1) / 9f);
                    mesh.Quad(new(xs, y0, zs), new(x1, y0, z1), new(x1, y1, z1), new(xs, y1, zs),
                        face * (.84f + .29f * Pattern(tile * 7 + row * 13 + (int)(south * 29f))));
                }
            }
        }
        Block(mesh, c, .16f, area.height + .48f, peak - .07f, peak + .055f, roof * 1.23f);
    }

    private static void Sanctuary(MapGeometry floor, MapGeometry mesh, MapGeometry shadows)
    {
        Rect hall = CapitalLayout.Temple;
        Rect steps = CapitalLayout.TempleSteps;
        Vector2 center = hall.center;
        Pave(floor, CapitalLayout.Centered(center + Vector2.down * 1.25f, 11f, 12.6f), .041f, Slate, .85f);
        for (int step = 0; step < 5; step++)
        {
            float south = steps.yMin + step * .31f;
            mesh.Prism(Rect.MinMaxRect(steps.xMin, south, steps.xMax, steps.yMax), .1f * step, .1f * (step + 1),
                Marble * 1.02f, Slate, Marble * .7f);
        }
        Block(mesh, center, hall.width, hall.height, 0f, .54f, Slate);
        Block(mesh, center + Vector2.up * .51f, hall.width - 1.25f, hall.height - 1.23f, .54f, 4.86f, Marble);
        Block(mesh, center, hall.width + .23f, hall.height + .19f, 4.83f, 5.18f, Marble);
        Block(mesh, center + Vector2.up * .63f, 6.1f, 7.1f, 5.13f, 5.85f, Basalt);
        Facet(mesh, center + Vector2.up * .63f, 3.15f, 5.8f, 7.6f, new Color32(86, 121, 114, 255), 12, .43f);
        Facet(mesh, center + Vector2.up * .63f, 1.35f, 7.58f, 8.41f, new Color32(109, 143, 125, 255), 12, .19f);
        Column(mesh, center + Vector2.up * .63f, .23f, 8.34f, 9.07f, Bronze, 8);
        Facet(mesh, center + Vector2.up * .63f, .31f, 9.06f, 9.53f, Amber, 8, 0f);

        for (int i = 0; i < 6; i++)
        {
            float x = Mathf.Lerp(-3.68f, 3.68f, i / 5f);
            if (i == 2 || i == 3) x += i == 2 ? -.39f : .39f;
            var pillar = new Vector2(x, hall.yMin + .38f);
            Column(mesh, pillar, .32f, .54f, 4.68f, Marble, 10);
            Block(mesh, pillar, .79f, .73f, .54f, .79f, Slate);
            Block(mesh, pillar, .83f, .78f, 4.56f, 4.86f, Marble);
        }

        float facade = hall.yMin + 1.10f;
        ArchPanel(mesh, new(0f, facade - .014f), .93f, .55f, 2.56f, Basalt * .65f);
        ArchPanel(mesh, new(0f, facade - .028f), .73f, .56f, 2.49f, Timber);
        for (int side = -1; side <= 1; side += 2)
        {
            float x = 2.04f * side;
            ArchPanel(mesh, new(x, facade - .016f), .49f, 2.02f, 3.63f, Slate);
            ArchPanel(mesh, new(x, facade - .032f), .35f, 2.12f, 3.54f,
                side < 0 ? new Color32(127, 173, 161, 255) : Amber * .87f);
            Panel(mesh, new(x, facade - .04f), .054f, 2.1f, 3.75f, Bronze);
        }
        for (int i = 0; i < 4; i++)
            Window(mesh, new(hall.xMin + .61f, hall.yMin + 2.1f + i * 1.45f), .66f, 2.71f, true);
        shadows.PrismShadow(hall, 7.7f, .42f);
    }

    private static void OuterGate(MapGeometry mesh, MapGeometry shadows, Vector2 outward, int index)
    {
        Vector2 center = CapitalLayout.GateCenter(outward);
        for (int side = -1; side <= 1; side += 2)
        {
            Rect pier = CapitalLayout.GatePier(outward, side);
            Vector2 foot = pier.center;
            Block(mesh, foot, pier.width, pier.height, 0f, 4.07f, Basalt);
            for (int band = 0; band < 8; band++)
                Block(mesh, foot, pier.width + .052f, pier.height + .052f, band * .49f, band * .49f + .11f, Slate);
            Block(mesh, foot, pier.width + .26f, pier.height + .26f, 4f, 4.25f, Marble);
            Facet(mesh, foot, .89f, 4.23f, 5.22f, Roofs[index], 4, .12f);
            shadows.PrismShadow(pier, 4.3f, .31f);
        }
        Arch(mesh, center, outward, 2.86f, 3.73f, 3.22f, Basalt, Slate);
    }

    private static void Arch(MapGeometry mesh, Vector2 p, Vector2 outward, float inner, float outer, float baseHeight, Color side, Color face)
    {
        Vector2 across = CapitalLayout.Across(outward);
        for (int i = 0; i < 16; i++)
        {
            float a = i * Mathf.PI / 16f + .007f, b = (i + 1) * Mathf.PI / 16f - .007f;
            Vector3 outerA = Point(a, outer, .46f), outerB = Point(b, outer, .46f);
            Vector3 innerA = Point(a, inner, .46f), innerB = Point(b, inner, .46f);
            Vector3 backOuterA = Point(a, outer, -.46f), backOuterB = Point(b, outer, -.46f);
            Vector3 backInnerA = Point(a, inner, -.46f), backInnerB = Point(b, inner, -.46f);
            Color stone = Color.Lerp(face, Marble, .14f + .24f * Pattern(i));
            mesh.Quad(innerA, outerA, outerB, innerB, stone);
            mesh.Quad(backOuterA, backInnerA, backInnerB, backOuterB, stone * .86f);
            mesh.Quad(outerA, backOuterA, backOuterB, outerB, stone);
            mesh.Quad(innerA, backInnerA, backInnerB, innerB, side);
        }

        Vector3 Point(float angle, float radius, float depth)
            => At(p + across * (Mathf.Cos(angle) * radius) + outward * depth, baseHeight + Mathf.Sin(angle) * radius);
    }

    private static void ArchPanel(MapGeometry mesh, Vector2 p, float radius, float bottom, float curve, Color color)
    {
        Panel(mesh, p, 2f * radius, bottom, curve, color);
        for (int i = 0; i < 12; i++)
        {
            float a = i * Mathf.PI / 12f, b = (i + 1) * Mathf.PI / 12f;
            mesh.Triangle(At(p, curve), new(p.x + radius * Mathf.Cos(a), p.y, -curve - radius * Mathf.Sin(a)),
                new(p.x + radius * Mathf.Cos(b), p.y, -curve - radius * Mathf.Sin(b)), color);
        }
    }

    private static void Window(MapGeometry mesh, Vector2 p, float width, float baseHeight, bool west, bool opposite = false, bool breathing = false)
    {
        Vector2 normal = west ? Vector2.left : Vector2.down;
        if (opposite) normal = -normal;
        Vector2 axis = west ? Vector2.up : Vector2.right;
        Color pane = Color.Lerp(Amber, Marble, .19f);
        if (breathing) pane.a = .5f;
        Face(p + normal * .016f, width + .15f, baseHeight - .11f, baseHeight + .73f, Timber);
        Face(p + normal * .036f, width, baseHeight, baseHeight + .59f, pane);
        Face(p + normal * .048f, .052f, baseHeight, baseHeight + .59f, Timber);
        Face(p + normal * .049f, width, baseHeight + .31f, baseHeight + .36f, Timber);
        Rect sill = CapitalLayout.Centered(p + normal * .04f, west ? .2f : width + .22f, west ? width + .22f : .2f);
        mesh.Prism(sill, baseHeight - .15f, baseHeight - .047f, Marble, Slate, Marble * .78f);

        void Face(Vector2 center, float size, float bottom, float top, Color color)
        {
            Vector2 a = center - axis * (size * .5f), b = center + axis * (size * .5f);
            mesh.Quad(At(a, bottom), At(b, bottom), At(b, top), At(a, top), color);
        }
    }

    private static void Panel(MapGeometry mesh, Vector2 p, float width, float bottom, float top, Color tint)
    {
        Vector2 a = p + Vector2.left * (width * .5f), b = p + Vector2.right * (width * .5f);
        mesh.Quad(At(a, bottom), At(b, bottom), At(b, top), At(a, top), tint);
    }

    private static void Block(MapGeometry mesh, Vector2 point, float width, float depth, float bottom, float top, Color tint)
        => mesh.Prism(CapitalLayout.Centered(point, width, depth), bottom, top, tint, tint * .78f, tint * .91f);

    private static void Column(MapGeometry mesh, Vector2 p, float radius, float bottom, float top, Color tint, int sides)
        => Facet(mesh, p, radius, bottom, top, tint, sides, radius);

    private static void Facet(MapGeometry mesh, Vector2 p, float radius, float bottom, float top, Color tint, int sides, float topRadius)
    {
        for (int i = 0; i < sides; i++)
        {
            float a = (i + .5f) * Mathf.PI * 2f / sides, b = (i + 1.5f) * Mathf.PI * 2f / sides;
            float light = .82f + .19f * Mathf.Cos((a + b) * .5f + 2.34f);
            Color face = tint * light;
            // Alpha carries the breathing-light marker for the lantern glass.
            face.a = tint.a;
            mesh.Quad(Polar(p, radius, a, bottom), Polar(p, radius, b, bottom),
                Polar(p, topRadius, b, top), Polar(p, topRadius, a, top), face);
            if (topRadius > 0f)
                mesh.Triangle(At(p, top), Polar(p, topRadius, a, top), Polar(p, topRadius, b, top), tint);
        }
    }
}
