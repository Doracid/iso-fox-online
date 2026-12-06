using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

[DefaultExecutionOrder(-30)]
public sealed class OverworldMap : MonoBehaviour
{
    [SerializeField] private SpriteRenderer ground;
    [SerializeField] private BoxCollider2D cottageFootprint;
    [SerializeField] private Transform boundary;

    private readonly List<Mesh> meshes = new();
    private readonly List<Material> materials = new();
    private Transform cityVisuals;
    private Transform entranceSignsVisual;
    private Transform cityCloseUpDetails;
    private Material citySurfaceMaterial, cityGroundMaterial;
    private bool trialSkyline;
    private Shader entranceOverlayShader;
    private Transform arenaVisuals;
    internal Bounds CitySceneryBounds { get; private set; }
    internal Bounds CityVisualBounds { get; private set; }

    internal void SetArenaView(bool inArena, bool away = false, bool showSkyline = false)
    {
        if (cityVisuals != null)
        {
            if (trialSkyline != showSkyline)
            {
                trialSkyline = showSkyline;
                // Move only the rendered city. The arena and all its physics stay in their own world coordinates.
                if (!showSkyline)
                {
                    cityVisuals.localPosition = Vector3.zero;
                    cityVisuals.localScale = Vector3.one;
                    SetSkylineHaze(0f);
                }
                entranceSignsVisual.gameObject.SetActive(!showSkyline);
                cityCloseUpDetails.gameObject.SetActive(!showSkyline);
            }
            cityVisuals.gameObject.SetActive(!inArena && (!away || showSkyline));
        }
        if (arenaVisuals != null) arenaVisuals.gameObject.SetActive(inArena);
    }

    internal void PresentTrialSkyline(Transform view, TrialFlight flight, float ascent, float glideAge)
    {
        if (!trialSkyline) return;

        // Translate the full-size city to the departure shot before pulling back to the aerial view.
        Vector3 departure = cityVisuals.parent.position + (Vector3)(flight.Landing - flight.Departure);
        Vector3 drift = new(2.8f * Mathf.Sin(glideAge * .093f), 2.3f * (1f - Mathf.Cos(glideAge * .081f)), 0f);
        Vector3 skyline = (Vector3)CapitalLayout.SurvivalTrial.center + view.forward * 54f - view.up * 4.2f + drift;
        cityVisuals.position = Vector3.Lerp(departure, skyline, ascent);
        cityVisuals.localScale = Vector3.one * Mathf.Lerp(1f, .25f, ascent);
        SetSkylineHaze(ascent);
    }

    private void SetSkylineHaze(float amount)
    {
        if (citySurfaceMaterial != null) citySurfaceMaterial.SetFloat("_Skyline", amount);
        if (cityGroundMaterial != null) cityGroundMaterial.SetFloat("_Skyline", amount);
    }

    private void Awake()
    {
        if (ground == null)
            return;

        if (cottageFootprint != null)
        {
            cottageFootprint.gameObject.SetActive(false);
        }
        if (boundary != null)
        {
            float edge = CapitalLayout.BoundaryDistance + .5f;
            float wallLength = CapitalLayout.Field.width + 2f;
            foreach (BoxCollider2D wall in boundary.GetComponentsInChildren<BoxCollider2D>())
            {
                Vector3 position = wall.transform.localPosition;
                bool vertical = Mathf.Abs(position.x) > Mathf.Abs(position.y);
                wall.transform.localPosition = vertical ? new(Mathf.Sign(position.x) * edge, 0f, 0f)
                    : new(0f, Mathf.Sign(position.y) * edge, 0f);
                wall.size = vertical ? new(1f, wallLength) : new(wallLength, 1f);
            }
        }

        var collision = new GameObject("主城建筑阻挡");
        collision.transform.SetParent(transform, false);
        PhysicsMaterial2D physicsMaterial = cottageFootprint != null ? cottageFootprint.sharedMaterial : null;
        CapitalScenery.AddColliders(collision, physicsMaterial);
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            return;

        Shader terrainShader = Resources.Load<Shader>("Maps/MoonlitForestGround");
        Shader particleShader = Resources.Load<Shader>("Maps/MoonlitForestParticles");
        Shader spriteShader = Shader.Find("Sprites/Default");
        Shader depthShader = Resources.Load<Shader>("ArenaCoverDepth");
        if (spriteShader == null || depthShader == null || !depthShader.isSupported)
            return;

        foreach (SpriteRenderer tile in GetComponentsInChildren<SpriteRenderer>())
            tile.enabled = false;

        cityVisuals = new GameObject("主城环境").transform;
        cityVisuals.SetParent(transform, false);
        cityCloseUpDetails = new GameObject("主城近景装饰").transform;
        cityCloseUpDetails.SetParent(cityVisuals, false);
        arenaVisuals = new GameObject("竞技场外围环境").transform;
        arenaVisuals.SetParent(transform, false);
        SetArenaView(false);

        Material shadowMaterial = CreateMaterial(spriteShader);
        shadowMaterial.mainTexture = Texture2D.whiteTexture;
        Shader cityShader = Resources.Load<Shader>("Maps/CapitalSurface");
        bool hasCitySurface = cityShader != null && cityShader.isSupported;
        Material cityMaterial = CreateMaterial(hasCitySurface ? cityShader : depthShader);
        Material groundMaterial = cityMaterial;
        if (hasCitySurface)
        {
            groundMaterial = CreateMaterial(cityShader);
            groundMaterial.SetFloat("_GroundDepthBias", 1f);
            citySurfaceMaterial = cityMaterial;
            cityGroundMaterial = groundMaterial;
        }
        Material motes = particleShader != null && particleShader.isSupported ? CreateMaterial(particleShader) : null;
        var floor = new MapGeometry();
        var architecture = new MapGeometry();
        var shadows = new MapGeometry();
        CapitalScenery.Build(floor, architecture, shadows);
        TdPortalView.Build(floor);
        var flowerMotes = new MoonlitForestMotes();
        CapitalScenery.MeadowFlowers(architecture, flowerMotes);
        var entranceSigns = new MapGeometry();
        Transform entranceView = Camera.main != null ? Camera.main.transform : null;
        CapitalScenery.EntranceSigns(entranceSigns, entranceView != null ? entranceView.right : Vector3.right,
            entranceView != null ? entranceView.up : Vector3.back);
        entranceOverlayShader = Resources.Load<Shader>("Maps/CapitalEntranceOverlay");
        bool overlaySupported = entranceOverlayShader != null && entranceOverlayShader.isSupported;
        Material entranceMaterial = overlaySupported ? CreateMaterial(entranceOverlayShader) : shadowMaterial;
        entranceMaterial.mainTexture = Texture2D.whiteTexture;
        if (overlaySupported) entranceMaterial.SetFloat("_IconAnimation", 1f);
        entranceSignsVisual = Draw(cityVisuals, "入口悬浮图标", entranceSigns.Build("入口悬浮图标"), entranceMaterial, overlaySupported ? 100 : 3);
        Transform cityGround = Draw(cityVisuals, "主城路面与广场", floor.Build("主城铺地"), groundMaterial, 0);
        Draw(cityVisuals, "中央地标与林地", architecture.Build("中央地标与林地"), cityMaterial, 2);
        Draw(cityVisuals, "中央地标与林地投影", shadows.Build("中央地标与林地投影"), shadowMaterial, 1);
        BuildStatues(cityMaterial);
        BuildWorksites();
        BuildCountryGroves(cityMaterial, shadowMaterial);
        Shader wellShader = Resources.Load<Shader>("Maps/CapitalWellWater");
        Material wellWater = cityMaterial;
        if (wellShader != null && wellShader.isSupported)
        {
            wellWater = CreateMaterial(wellShader);
            wellWater.SetFloat("_BasinRadius", CapitalScenery.PlazaWellInnerRadius);
        }
        Draw(cityVisuals, "水井水面", CapitalScenery.PlazaWellWater(), wellWater, 2);
        if (motes != null)
        {
            Draw(cityCloseUpDetails, "水井流光", CapitalScenery.PlazaWellMotes(), motes, 3);
            Draw(cityCloseUpDetails, "野花微光", flowerMotes.Build("野花微光"), motes, 3);
        }

        for (int i = 0; i < CapitalLayout.Districts.Length; i++)
        {
            var paving = new MapGeometry();
            var houses = new MapGeometry();
            var houseShadows = new MapGeometry();
            CapitalScenery.BuildDistrict(paving, houses, houseShadows, i);
            var district = new GameObject($"街区 {i / CapitalLayout.DistrictsPerAxis + 1}-{i % CapitalLayout.DistrictsPerAxis + 1}").transform;
            district.SetParent(cityVisuals, false);
            Draw(district, "街区路面", paving.Build("街区路面"), groundMaterial, 0);
            Draw(district, "街区房屋", houses.Build("街区房屋"), cityMaterial, 2);
            Draw(district, "街区房屋投影", houseShadows.Build("街区房屋投影"), shadowMaterial, 1);
        }
        var bounds = new Bounds(cityVisuals.position, Vector3.zero);
        foreach (MeshRenderer renderer in cityVisuals.GetComponentsInChildren<MeshRenderer>())
            if (renderer.transform != cityGround) bounds.Encapsulate(renderer.bounds);
        CitySceneryBounds = bounds;
        bounds.Encapsulate(cityGround.GetComponent<MeshRenderer>().bounds);
        CityVisualBounds = bounds;

        if (terrainShader != null && terrainShader.isSupported)
        {
            var grove = new MapGeometry();
            var arenaShadows = new MapGeometry();
            var particles = new MoonlitForestMotes();
            Material surface = CreateMaterial(terrainShader);
            Rect arena = ArenaMap.Field;
            surface.EnableKeyword("FOREST_ARENA");
            surface.SetVector("_ArenaHalfSize", new Vector4(arena.width * .5f, arena.height * .5f, 0f, 0f));
            MoonlitForestScenery.BuildArenaSurrounds(grove, arenaShadows, particles, arena);
            Rect terrain = CapitalLayout.Centered(ArenaMap.Center, 128f, 128f);
            Draw(arenaVisuals, "竞技场外围月光林地", MapGeometry.TexturedGround(terrain, "竞技场外围林地", z: .1f), surface, -8);
            Draw(arenaVisuals, "竞技场外围林地光影", arenaShadows.Build("竞技场外围光影"), shadowMaterial, 1);
            Draw(arenaVisuals, "竞技场外围古树与紫晶", grove.Build("竞技场外围植被"), CreateMaterial(depthShader), 2);
            if (motes != null)
                Draw(arenaVisuals, "竞技场外围流萤", particles.Build(), motes, 2);
        }
    }

    private Material CreateMaterial(Shader shader)
    {
        var material = new Material(shader);
        materials.Add(material);
        return material;
    }

    private void BuildCountryGroves(Material surface, Material shadowMaterial)
    {
        var chunks = new Dictionary<Vector2Int, (MapGeometry Trees, MapGeometry Shadows)>();
        foreach (var (point, scale, seed, evergreen) in CapitalScenery.CountryTrees())
        {
            var cell = Vector2Int.FloorToInt(point / 64f);
            if (!chunks.TryGetValue(cell, out var chunk)) chunks[cell] = chunk = (new(), new());
            CapitalScenery.Tree(chunk.Trees, chunk.Shadows, point, scale, seed, evergreen);
        }
        foreach (var pair in chunks)
        {
            string name = "城外树林 " + pair.Key;
            Draw(cityVisuals, name, pair.Value.Trees.Build(name), surface, 2);
            Draw(cityVisuals, name + "投影", pair.Value.Shadows.Build(name + "投影"), shadowMaterial, 1);
        }
    }

    private readonly List<Sprite> worksiteSprites = new();
    private void BuildWorksites()
    {
        Camera camera = Camera.main;
        foreach (var site in ValleyMarket.Worksites)
        {
            var art = Resources.Load<Texture2D>("Market/" + site.Art);
            if (art == null) { Debug.LogError("Missing worksite art: " + site.Art); continue; }
            var item = new GameObject(site.Name, typeof(SpriteRenderer));
            item.transform.SetParent(cityCloseUpDetails, false);
            // Stand the illustration behind the open work pad, facing the isometric camera.
            Vector2 back = camera != null ? ((Vector2)camera.transform.up).normalized : Vector2.one.normalized;
            item.transform.position = site.Position + back * 3.5f;
            if (camera != null) item.transform.rotation = camera.transform.rotation;
            var sprite = Sprite.Create(art, new Rect(0, 0, art.width, art.height), new Vector2(.5f, .08f), 15f);
            worksiteSprites.Add(sprite);
            var renderer = item.GetComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingOrder = 2;
        }
    }

    private void BuildStatues(Material fallback)
    {
        Shader shader = Resources.Load<Shader>("Maps/CapitalMarble");
        Material stone = shader != null && shader.isSupported ? CreateMaterial(shader) : fallback;
        for (int i = 0; i < CapitalLayout.Statues.Length; i++)
        {
            string name = CapitalStatues.Names[i];
            Transform statue = Draw(cityVisuals, name, CapitalStatues.Build(i), stone, 2);
            statue.SetPositionAndRotation(CapitalLayout.Statues[i], CapitalStatues.Rotation(i));
        }
    }

    private Transform Draw(Transform parent, string label, Mesh mesh, Material material, int sortOrder)
    {
        meshes.Add(mesh);
        var item = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer));
        item.transform.SetParent(parent, false);
        item.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = item.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.sortingOrder = sortOrder;
        return item.transform;
    }

    private void OnDestroy()
    {
        foreach (Sprite sprite in worksiteSprites) Destroy(sprite);
        foreach (Mesh mesh in meshes)
            Destroy(mesh);
        foreach (Material material in materials)
            Destroy(material);
    }
}
