using UnityEngine;

public sealed partial class TrialCombatArena
{
    private const float SurvivalWallWidth = .28f;
    private const float SurvivalWallHeight = 1.05f;
    private Mesh survivalMesh, survivalFloorMesh;
    private Material survivalMaterial, survivalFloorMaterial;
    private Transform survivalDeck;
    private float deckProgress = 1f;
    private bool survivalRunning;

    internal void PresentTrialDeck(float flightProgress)
    {
        if (survivalDeck == null || deckProgress == flightProgress) return;
        deckProgress = flightProgress;
        float rise = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.52f, 1f, flightProgress));
        survivalDeck.gameObject.SetActive(rise > 0f);
        survivalDeck.localScale = Vector3.one * Mathf.Lerp(.35f, 1f, rise);
        survivalDeck.localPosition = Vector3.forward * Mathf.Lerp(9f, 0f, rise);
    }

    private void BuildSurvivalTrial()
    {
        Rect area = CapitalLayout.SurvivalTrial;
        transform.position = area.center;
        formGround.enabled = false;
        if (dummy != null) dummy.transform.localPosition = new Vector3(-5f, 4.5f, 0f);
        if (movingDummy != null) movingDummy.transform.localPosition = new Vector3(5f, 5.5f, 0f);
        target.health = 72f;
        target.respawnDelay = 3f;

        var fence = new MapGeometry();
        float half = area.width * .5f;
        for (int side = -1; side <= 1; side += 2)
        {
            FenceLine(new Vector2(side * half, 0f), vertical: true);
            FenceLine(new Vector2(0f, side * half), vertical: false);
        }

        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        Shader shader = Resources.Load<Shader>("Maps/CapitalSurface") ?? Resources.Load<Shader>("ArenaCoverDepth");
        if (shader == null) return;
        survivalDeck = new GameObject("空中试炼台").transform;
        survivalDeck.SetParent(transform, false);
        survivalMaterial = new Material(shader);
        survivalFloorMaterial = new Material(shader);
        if (survivalFloorMaterial.HasProperty("_GroundDepthBias")) survivalFloorMaterial.SetFloat("_GroundDepthBias", 1f);

        var floor = new MapGeometry();
        // The masonry is below the playable deck and gives the platform a visible edge against the city.
        Rect deck = CapitalLayout.Centered(Vector2.zero, area.width + .42f, area.height + .42f);
        DeckSides(deck, .32f, .085f,
            new Color32(70, 83, 113, 255), new Color32(88, 101, 128, 255));
        DeckSides(CapitalLayout.Centered(Vector2.zero, area.width + .16f, area.height + .16f), 1.18f, .32f,
            new Color32(44, 56, 85, 255), new Color32(59, 72, 102, 255));
        DeckSides(deck, 1.38f, 1.18f,
            new Color32(51, 70, 99, 255), new Color32(66, 90, 117, 255));
        floor.Tile(CapitalLayout.Centered(Vector2.zero, area.width, area.height), .085f, new Color32(49, 58, 78, 255));
        for (int y = 0; y < 20; y++)
        for (int x = 0; x < 20; x++)
        {
            Color tile = (x + y) % 2 == 0 ? new Color32(82, 91, 111, 255) : new Color32(73, 83, 103, 255);
            floor.Tile(new Rect(-half + x + .018f, -half + y + .018f, .964f, .964f), .079f, tile);
        }
        survivalFloorMesh = Draw(floor, "试炼场石砖", survivalFloorMaterial);
        survivalMesh = Draw(fence, "试炼场方形围栏", survivalMaterial);

        void DeckSides(Rect rim, float bottom, float top, Color west, Color south)
        {
            float x = rim.xMin, y = rim.yMin, right = rim.xMax, far = rim.yMax;
            fence.Quad(new(x, y, bottom), new(x, far, bottom), new(x, far, top), new(x, y, top), west);
            fence.Quad(new(right, y, bottom), new(x, y, bottom), new(x, y, top), new(right, y, top), south);
            fence.Quad(new(right, far, bottom), new(right, y, bottom), new(right, y, top), new(right, far, top), west);
            fence.Quad(new(x, far, bottom), new(right, far, bottom), new(right, far, top), new(x, far, top), south);
        }

        void FenceLine(Vector2 center, bool vertical)
        {
            Vector2 size = vertical ? new Vector2(SurvivalWallWidth, area.height) : new Vector2(area.width, SurvivalWallWidth);
            var wall = gameObject.AddComponent<BoxCollider2D>();
            wall.offset = center;
            wall.size = size;
            Rect strip = CapitalLayout.Centered(center, size.x, size.y);
            fence.Prism(strip, .27f, .42f, new Color32(116, 90, 68, 255),
                new Color32(80, 62, 54, 255), new Color32(94, 76, 59, 255));
            fence.Prism(strip, .73f, .87f, new Color32(150, 118, 87, 255),
                new Color32(88, 66, 52, 255), new Color32(117, 84, 62, 255));
            for (int post = -4; post <= 4; post++)
            {
                Vector2 p = center + (vertical ? Vector2.up : Vector2.right) * (post * area.width * .125f);
                fence.Prism(CapitalLayout.Centered(p, .34f, .34f), 0f, SurvivalWallHeight,
                    new Color32(170, 143, 116, 255), new Color32(105, 82, 66, 255), new Color32(126, 99, 79, 255));
            }
        }

        Mesh Draw(MapGeometry geometry, string label, Material material)
        {
            var visual = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer));
            visual.transform.SetParent(survivalDeck, false);
            Mesh mesh = geometry.Build(label);
            visual.GetComponent<MeshFilter>().sharedMesh = mesh;
            visual.GetComponent<MeshRenderer>().sharedMaterial = material;
            return mesh;
        }
    }

    private bool AdvanceSurvivalTrial(double now)
    {
        bool occupied = false;
        var clients = host.NetworkManager.ConnectedClientsList;
        foreach (var client in clients)
            if (client.PlayerObject != null && client.PlayerObject.TryGetComponent(out NetworkFox player)
                && player.IsSpawned && player.IsInSurvivalTrial && !player.IsRisingToTrial)
            {
                occupied = true;
                break;
            }
        if (!occupied)
        {
            if (!survivalRunning) return false;
            survivalRunning = false;
            CombatWorld?.Reset();
            shots.Clear();
            foreach (PracticeTarget item in targets)
            {
                item.State = default;
                PublishTarget(item);
            }
            return false;
        }

        if (!survivalRunning)
        {
            survivalRunning = true;
            for (int i = 0; i < targets.Count; i++)
                targets[i].RespawnAt = now + 1f + i * .75f;
        }
        foreach (PracticeTarget item in targets)
        {
            if (!item.State.Visible)
            {
                if (now >= item.RespawnAt) ResetTarget(item);
                continue;
            }

            NetworkFox nearest = null;
            float minimum = float.MaxValue;
            foreach (var client in clients)
            {
                if (client.PlayerObject == null || !client.PlayerObject.TryGetComponent(out NetworkFox player)
                    || !player.IsSpawned || !player.IsInSurvivalTrial || player.IsRisingToTrial) continue;
                float distance = (player.TrialPosition - item.State.Position).sqrMagnitude;
                if (distance >= minimum) continue;
                minimum = distance;
                nearest = player;
            }
            if (nearest == null) continue;

            if (item.RetreatUntil > 0d)
                AdvanceTarget(item, now);
            else if (minimum > .93f * .93f)
            {
                item.State.Position = ClampToArena(Vector2.MoveTowards(item.State.Position, nearest.TrialPosition, 3.1f * Time.fixedDeltaTime));
                PublishTarget(item);
            }
        }
        return true;
    }
}
