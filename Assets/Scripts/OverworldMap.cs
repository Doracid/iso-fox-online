using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

[DefaultExecutionOrder(-30)]
public sealed class OverworldMap : MonoBehaviour
{
    [SerializeField] private SpriteRenderer ground;
    [SerializeField] private BoxCollider2D cottageFootprint;
    [SerializeField] private Transform boundary;
    [SerializeField] private Transform practice;

    private readonly List<Mesh> meshes = new();
    private readonly List<Material> materials = new();
    private Transform cityVisuals;
    private Transform arenaVisuals;
    internal Bounds CitySceneryBounds { get; private set; }
    internal Bounds CityVisualBounds { get; private set; }

    internal void SetArenaView(bool inArena)
    {
        if (cityVisuals != null) cityVisuals.gameObject.SetActive(!inArena);
        if (arenaVisuals != null) arenaVisuals.gameObject.SetActive(inArena);
    }

    private void Awake()
    {
        if (ground == null)
            return;

        if (cottageFootprint != null)
        {
            cottageFootprint.transform.position = CapitalLayout.Cottage;
            cottageFootprint.size = CapitalLayout.CottageFootprint.size;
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
        if (practice != null) practice.position = CapitalLayout.Practice.center;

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
        arenaVisuals = new GameObject("竞技场外围环境").transform;
        arenaVisuals.SetParent(transform, false);
        SetArenaView(false);

        Material shadowMaterial = CreateMaterial(spriteShader);
        shadowMaterial.mainTexture = Texture2D.whiteTexture;
        Shader cityShader = Resources.Load<Shader>("Maps/CapitalSurface");
        Material cityMaterial = CreateMaterial(cityShader != null && cityShader.isSupported ? cityShader : depthShader);
        Material motes = particleShader != null && particleShader.isSupported ? CreateMaterial(particleShader) : null;
        var floor = new MapGeometry();
        var architecture = new MapGeometry();
        var shadows = new MapGeometry();
        CapitalScenery.Build(floor, architecture, shadows);
        Transform cityGround = Draw(cityVisuals, "主城路面与广场", floor.Build("主城铺地"), cityMaterial, 0);
        Draw(cityVisuals, "中央地标与林地", architecture.Build("中央地标与林地"), cityMaterial, 2);
        Draw(cityVisuals, "中央地标与林地投影", shadows.Build("中央地标与林地投影"), shadowMaterial, 1);
        BuildStatues(cityMaterial);
        Shader wellShader = Resources.Load<Shader>("Maps/CapitalWellWater");
        Material wellWater = cityMaterial;
        if (wellShader != null && wellShader.isSupported)
        {
            wellWater = CreateMaterial(wellShader);
            wellWater.SetFloat("_BasinRadius", CapitalScenery.PlazaWellInnerRadius);
        }
        Draw(cityVisuals, "水井水面", CapitalScenery.PlazaWellWater(), wellWater, 2);
        if (motes != null)
            Draw(cityVisuals, "水井流光", CapitalScenery.PlazaWellMotes(), motes, 3);

        for (int i = 0; i < CapitalLayout.Districts.Length; i++)
        {
            var paving = new MapGeometry();
            var houses = new MapGeometry();
            var houseShadows = new MapGeometry();
            CapitalScenery.BuildDistrict(paving, houses, houseShadows, i);
            var district = new GameObject($"街区 {i / CapitalLayout.DistrictsPerAxis + 1}-{i % CapitalLayout.DistrictsPerAxis + 1}").transform;
            district.SetParent(cityVisuals, false);
            Draw(district, "街区路面", paving.Build("街区路面"), cityMaterial, 0);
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
        foreach (Mesh mesh in meshes)
            Destroy(mesh);
        foreach (Material material in materials)
            Destroy(material);
    }
}
