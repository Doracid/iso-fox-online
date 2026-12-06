using UnityEngine;

internal sealed partial class ChallengeStage
{
    private Material terrainMaterial, mistMaterial;

    private void BuildLevel()
    {
        Vector3 origin = ChallengeLayout.Origin;
        var rocks = new MapGeometry();
        var ground = new MapGeometry();
        rocks.Tile(new Rect(-70, -60, 140, 120), 9f, new Color32(12, 24, 39, 255));
        Rect[] banks = { ChallengeLayout.NearBank, ChallengeLayout.FarBank, ChallengeLayout.FenceRidge, ChallengeLayout.ExitBank };
        for (int bank = 0; bank < banks.Length; bank++)
        {
            Vector2[] polygon = BankPolygon(banks[bank]);
            Cliff(rocks, polygon, 0f, -3.5f, bank);
            for (int i = 0; i < polygon.Length; i++)
                ground.Triangle((Vector3)banks[bank].center, polygon[i], polygon[(i + 1) % polygon.Length],
                    new Color32(38, 76, 73, 255));
        }
        const float firstRockDepth = 2.5f;
        const int rockHeightVariants = 3;
        for (int i = 0; i < 9; i++)
        {
            float x = -22f + i * 5.6f;
            float y = i % 2 == 0 ? 15f + i % 3 : -17f - i % 3;
            Rect island = new(x, y, 3f + i % 3, 3.2f);
            Vector2[] polygon = BankPolygon(island);
            float top = -(firstRockDepth + i % rockHeightVariants);
            Cliff(rocks, polygon, top, -9f, i + 3);
            for (int p = 0; p < polygon.Length; p++)
                rocks.Triangle(new Vector3(island.center.x, island.center.y, -top),
                    new Vector3(polygon[p].x, polygon[p].y, -top),
                    new Vector3(polygon[(p + 1) % polygon.Length].x, polygon[(p + 1) % polygon.Length].y, -top),
                    new Color32(35, 57, 69, 255));
        }
        Draw("月雾峡谷的层岩", rocks, origin);
        var grass = Draw("月光林地", ground, origin);
        Shader grassShader = Resources.Load<Shader>("ChallengeTerrain");
        if (grassShader != null && grassShader.isSupported)
        {
            terrainMaterial = new Material(grassShader);
            grass.GetComponent<MeshRenderer>().sharedMaterial = terrainMaterial;
        }

        var architecture = new MapGeometry();
        BuildBrokenBridge(architecture, ChallengeLayout.NearBridge, false);
        BuildBrokenBridge(architecture, ChallengeLayout.FarBridge, true);
        BuildBrokenBridge(architecture, ChallengeLayout.FencePath, false, brokenEnds: false, deckHeight: .006f);
        for (int i = 0; i < 9; i++)
        {
            float x = i < 4 ? -11f + i * 1.3f : 7.8f + (i - 4) * .8f;
            float y = Mathf.Sin(i * 1.8f) * .23f;
            float size = .37f + i % 3 * .06f;
            Stone(architecture, new Rect(x - size, y - size, size * 2, size * 2), -.04f, -.008f,
                new Color32(91, 115, 116, 255));
        }
        Draw("风化桥板与石径", architecture, origin);
        var checkpoint = new MapGeometry();
        for (int i = 0; i < 32; i++)
        {
            float a = i * Mathf.PI / 16f, b = (i + 1) * Mathf.PI / 16f;
            Vector3 center = (Vector3)ChallengeLayout.BridgeCheckpoint + Vector3.back * .025f;
            checkpoint.Quad(center + new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0) * .95f,
                center + new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0) * 1.02f,
                center + new Vector3(Mathf.Cos(b), Mathf.Sin(b), 0) * 1.02f,
                center + new Vector3(Mathf.Cos(b), Mathf.Sin(b), 0) * .95f, new Color32(135, 220, 204, 180));
        }
        Draw("桥后存档法阵", checkpoint, origin, true);
        BuildFence();

        var grove = new MapGeometry();
        var shadows = new MapGeometry();
        var motes = new MoonlitForestMotes();
        MoonlitForestScenery.BuildChallengeGroves(grove, shadows, motes);
        MoonlitForestScenery.PortalArch(grove, shadows, motes, ChallengeLayout.Finish, new System.Random(519));
        Draw("月雾林中的古树与月门", grove, origin);
        Draw("林间微光", shadows, origin, true).GetComponent<MeshRenderer>().sortingOrder = 1;
        if (groveParticles != null)
        {
            Mesh mesh = motes.Build();
            meshes.Add(mesh);
            var particles = new GameObject("峡谷流萤", typeof(MeshFilter), typeof(MeshRenderer));
            particles.transform.SetParent(transform, false);
            particles.transform.position = origin;
            particles.GetComponent<MeshFilter>().sharedMesh = mesh;
            particles.GetComponent<MeshRenderer>().sharedMaterial = groveParticles;
            particles.GetComponent<MeshRenderer>().sortingOrder = 2;
        }
        Shader mistShader = Resources.Load<Shader>("ChallengeMist");
        if (mistShader != null && mistShader.isSupported)
        {
            mistMaterial = new Material(mistShader);
            // Keep the mist just behind the lowest rock caps so it never shares their depth.
            float mistDepth = firstRockDepth + (rockHeightVariants - 1) + .1f;
            Mesh mesh = MapGeometry.TexturedGround(new Rect(-40, -28, 80, 56), "峡谷雾海", z: mistDepth);
            meshes.Add(mesh);
            var fog = new GameObject("缓慢流动的月雾", typeof(MeshFilter), typeof(MeshRenderer));
            fog.transform.SetParent(transform, false);
            fog.transform.position = origin;
            fog.GetComponent<MeshFilter>().sharedMesh = mesh;
            fog.GetComponent<MeshRenderer>().sharedMaterial = mistMaterial;
        }

        var path = new MapGeometry();
        for (int i = 0; i < 10; i++)
        {
            float x = -3f + i * .7f;
            Stone(path, new Rect(x, -1.45f, .65f, 2.9f), -.12f, 0, new Color32(130, 216, 210, 255));
        }
        bridge = Draw("角色机制生成的临时桥", path, origin);
        bridge.SetActive(false);
    }

    private static Vector2[] BankPolygon(Rect area)
    {
        const float cut = 1.1f;
        return new[]
        {
            new Vector2(area.xMin + cut, area.yMin), new Vector2(area.xMax - cut, area.yMin),
            new Vector2(area.xMax, area.yMin + cut), new Vector2(area.xMax, area.yMax - cut),
            new Vector2(area.xMax - cut, area.yMax), new Vector2(area.xMin + cut, area.yMax),
            new Vector2(area.xMin, area.yMax - cut), new Vector2(area.xMin, area.yMin + cut)
        };
    }

    private static void Cliff(MapGeometry mesh, Vector2[] outline, float top, float bottom, int seed)
    {
        Vector2 center = Vector2.zero;
        foreach (Vector2 p in outline) center += p / outline.Length;
        for (int side = 0; side < outline.Length; side++)
        {
            Vector2 from = outline[side], to = outline[(side + 1) % outline.Length];
            int sections = Mathf.CeilToInt(Vector2.Distance(from, to) / 1.6f);
            for (int i = 0; i < sections; i++)
            {
                Vector2 a = Vector2.Lerp(from, to, i / (float)sections), b = Vector2.Lerp(from, to, (i + 1f) / sections);
                Vector2 midA = Vector2.Lerp(a, center, .025f), midB = Vector2.Lerp(b, center, .025f);
                Vector2 lowA = Vector2.Lerp(a, center, .12f), lowB = Vector2.Lerp(b, center, .12f);
                float band = Mathf.Lerp(top, bottom, .4f + .05f * Mathf.Sin(i * 2f + seed));
                Color stone = Color.Lerp(new Color32(44, 66, 77, 255), new Color32(65, 89, 95, 255), (i + side + seed) % 3 / 2f);
                Vector3 aa = new(a.x, a.y, -top), bb = new(b.x, b.y, -top);
                Vector3 ma = new(midA.x, midA.y, -band), mb = new(midB.x, midB.y, -band);
                mesh.Triangle(aa, bb, ma, stone);
                mesh.Triangle(bb, mb, ma, stone * .84f);
                mesh.Quad(ma, mb, new Vector3(lowB.x, lowB.y, -bottom), new Vector3(lowA.x, lowA.y, -bottom), stone * .57f);
            }
        }
    }

    private static void BuildBrokenBridge(MapGeometry mesh, Rect deck, bool far, bool brokenEnds = true, float deckHeight = 0f)
    {
        for (int i = 0; i < 7; i++)
        {
            float x = deck.xMin + i * deck.width / 7f;
            float cut = i % 3 * .035f;
            Color wood = Color.Lerp(new Color32(110, 108, 99, 255), new Color32(141, 135, 116, 255), i % 3 / 2f);
            Stone(mesh, new Rect(x, deck.yMin + .12f + cut, deck.width / 7f - .04f, deck.height - .24f - cut * 2), -.17f, deckHeight, wood);
            mesh.Tile(new Rect(x + .09f, deck.yMin + .4f, .022f, deck.height - .8f), -deckHeight - .005f, wood * .73f);
        }
        for (int side = -1; side <= 1; side += 2)
        {
            float y = deck.center.y + side * (deck.height * .5f - .08f);
            for (int end = 0; end < 2; end++)
            {
                float x = end == 0 ? deck.xMin + .12f : deck.xMax - .12f;
                Stone(mesh, new Rect(x - .1f, y - .1f, .2f, .2f), -.16f, .78f, new Color32(102, 89, 78, 255));
                Stone(mesh, new Rect(x - .13f, y - .13f, .26f, .26f), .76f, .85f, new Color32(160, 148, 121, 255));
            }
            for (int segment = 0; segment < 8; segment++)
            {
                float t = segment / 8f, next = (segment + 1f) / 8f;
                Rope(mesh, new Vector3(Mathf.Lerp(deck.xMin + .12f, deck.xMax - .12f, t), y, -.64f + Mathf.Sin(t * Mathf.PI) * .12f),
                    new Vector3(Mathf.Lerp(deck.xMin + .12f, deck.xMax - .12f, next), y, -.64f + Mathf.Sin(next * Mathf.PI) * .12f));
            }
            if (brokenEnds)
            {
                float broken = far ? deck.xMin : deck.xMax;
                Rope(mesh, new Vector3(broken, y, -.6f), new Vector3(broken + (far ? -.35f : .35f), y + side * .06f, .45f));
            }
        }
    }

    private static void Rope(MapGeometry mesh, Vector3 from, Vector3 to)
    {
        Vector3 normal = Vector3.Cross((to - from).normalized, Vector3.up).normalized * .025f;
        mesh.Quad(from - normal, from + normal, to + normal, to - normal, new Color32(128, 128, 109, 255));
    }
}
