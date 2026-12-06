using System.Collections;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;

[DefaultExecutionOrder(90)]
internal sealed partial class ChallengeStage : MonoBehaviour
{
    internal static ChallengeStage Active { get; private set; }
    private readonly List<Mesh> meshes = new();
    private readonly Dictionary<NetworkFox, PlayerPresentation> people = new();
    private Material solid, glow, groveParticles;
    private GameObject bridge;
    private Canvas entranceCanvas;
    private RectTransform entranceHud;
    private Text entrancePrompt;
    private Font font;
    private ChallengeHud hud;
    private TrialCombatEffects foxClawEffects;
    private NetworkFox Local => NetworkManager.Singleton?.LocalClient?.PlayerObject?.GetComponent<NetworkFox>();
    internal bool IsPanelOpen(NetworkFox player) => player.IsLocalHuman && player.IsInChallenge && hud?.IsOpen == true;
    internal bool PointerInHud => hud?.PointerInHud == true;

    private sealed class PlayerPresentation
    {
        internal GameObject Phone;
        internal MeshRenderer PhoneShadow;
        internal readonly MaterialPropertyBlock PhoneShadowTint = new();
        internal Transform[] Sparks;
        internal LineRenderer Aura;
        internal Vector3 Scale;
    }
    internal void Initialize()
    {
        Active = this;
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        solid = new Material(Resources.Load<Shader>("ArenaCoverDepth") ?? Shader.Find("Sprites/Default"));
        solid.mainTexture = Texture2D.whiteTexture;
        glow = new Material(Shader.Find("Sprites/Default"));
        glow.mainTexture = Texture2D.whiteTexture;
        font = FindAnyObjectByType<HudLanguage>()?.ChineseFont ?? Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        BuildLevel();
    }

    private GameObject Draw(string name, MapGeometry geometry, Vector3 position, bool luminous = false)
    {
        var root = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        root.transform.SetParent(transform, false);
        root.transform.position = position;
        Mesh mesh = geometry.Build(name);
        meshes.Add(mesh);
        root.GetComponent<MeshFilter>().sharedMesh = mesh;
        root.GetComponent<MeshRenderer>().sharedMaterial = luminous ? glow : solid;
        return root;
    }

    internal void ShowFireball(Vector2 from, Vector2 to, float height, float duration)
    {
        if (glow != null) StartCoroutine(AnimateFireball(from, to, height, duration));
    }

    private IEnumerator AnimateFireball(Vector2 from, Vector2 to, float height, float duration)
    {
        var visual = new GameObject("闯关火球", typeof(LineRenderer));
        visual.transform.SetParent(transform, false);
        var trail = visual.GetComponent<LineRenderer>();
        trail.sharedMaterial = glow;
        trail.startWidth = .08f;
        trail.endWidth = .34f;
        trail.startColor = new Color(1f, .24f, .04f, .3f);
        trail.endColor = new Color(1f, .78f, .28f);
        trail.numCapVertices = 5;
        trail.sortingOrder = 4;
        Vector3 lift = Vector3.back * height;
        double started = Time.unscaledTimeAsDouble;
        duration = Mathf.Max(.05f, duration);
        for (float time = 0f; time < 1f; time = (float)(Time.unscaledTimeAsDouble - started) / duration)
        {
            trail.SetPosition(0, (Vector3)Vector2.Lerp(from, to, time - .16f) + lift);
            trail.SetPosition(1, (Vector3)Vector2.Lerp(from, to, time) + lift);
            yield return null;
        }
        Destroy(visual);
    }

    private void LateUpdate()
    {
        foxClawEffects?.Tick();
        NetworkFox player = Local;
        bool near = player != null && player.IsSpawned && !player.IsInChallenge && !player.InTdMatch
            && !player.InMatchArena && Vector2.Distance(player.TrialPosition, ChallengeLayout.Entrance) <= ArenaMap.PortalNoticeRadius;
        if (!near)
        {
            if (entrancePrompt != null) entrancePrompt.gameObject.SetActive(false);
            return;
        }
        if (entrancePrompt == null)
        {
            entranceCanvas = GameObject.Find("HUD")?.GetComponent<Canvas>();
            if (entranceCanvas == null) return;
            entranceHud = new GameObject("闯关入口 HUD", typeof(RectTransform)).GetComponent<RectTransform>();
            entranceHud.SetParent(entranceCanvas.transform, false);
            entranceHud.anchorMin = Vector2.zero;
            entranceHud.anchorMax = Vector2.one;
            entranceHud.offsetMin = entranceHud.offsetMax = Vector2.zero;
            entrancePrompt = new GameObject("闯关入口提示", typeof(RectTransform), typeof(Text), typeof(Outline)).GetComponent<Text>();
            entrancePrompt.rectTransform.SetParent(entranceHud, false);
            entrancePrompt.rectTransform.anchorMin = entrancePrompt.rectTransform.anchorMax = Vector2.one * .5f;
            entrancePrompt.rectTransform.sizeDelta = new Vector2(490, 69);
            entrancePrompt.font = entranceCanvas.GetComponent<HudLanguage>()?.ChineseFont ?? font;
            entrancePrompt.fontSize = 18;
            entrancePrompt.color = new Color32(35, 57, 64, 255);
            entrancePrompt.alignment = TextAnchor.MiddleCenter;
            entrancePrompt.supportRichText = false;
            entrancePrompt.raycastTarget = false;
            Outline outline = entrancePrompt.GetComponent<Outline>();
            outline.effectColor = new Color32(247, 249, 245, 195);
            outline.effectDistance = new Vector2(1f, -1f);
        }
        entrancePrompt.gameObject.SetActive(true);
        double until = player.ChallengeEntranceAt;
        string status = until > 0d
            ? Mathf.Clamp(Mathf.CeilToInt((float)(until - player.NetworkManager.ServerTime.Time)), 1, 3).ToString()
            : "站在法阵内 3 秒进入";
        entrancePrompt.text = "闯关 · 月雾断桥\n" + status;
        Camera camera = Camera.main;
        if (camera == null) return;
        Vector3 screen = camera.WorldToScreenPoint((Vector3)ChallengeLayout.Entrance + camera.transform.up * 2.35f);
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(entranceHud, screen,
            entranceCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : entranceCanvas.worldCamera, out Vector2 position))
            entrancePrompt.rectTransform.anchoredPosition = position;
    }


    private static void Stone(MapGeometry geometry, Rect rect, float from, float to, Color top)
        => geometry.Prism(rect, from, to, top, top * .62f, top * .79f);

    internal void ToggleConsole(NetworkFox player)
    {
        if (player.IsLocalHuman) hud?.ToggleConsole();
    }

    internal void ToggleLibrary(NetworkFox player) { if (player.IsLocalHuman) hud?.ToggleLibrary(); }
    internal void ClosePanels(NetworkFox player) { if (player.IsLocalHuman) hud?.ClosePanels(); }

    private void Update()
    {
        if (solid == null) return;
        NetworkFox local = Local;
        if (hud == null && GameObject.Find("HUD")?.GetComponent<Canvas>() is Canvas canvas)
            hud = new ChallengeHud(canvas, font);
        hud?.Tick(local);
        PresentFence(local);
        if (bridge != null) bridge.SetActive(local != null && local.ChallengeBridgeActive);
        if (local != null && local.IsInChallenge && Input.GetKeyDown(KeyCode.Escape))
            hud?.ClosePanels();
        var stale = new List<NetworkFox>();
        foreach (var pair in people)
            if (pair.Key == null || !pair.Key.IsSpawned || !pair.Key.IsInChallenge) stale.Add(pair.Key);
        foreach (NetworkFox person in stale)
        {
            PlayerPresentation visual = people[person];
            if (person != null && person.CombatAnimator?.Artwork != null)
                person.CombatAnimator.Artwork.transform.localScale = visual.Scale;
            Destroy(visual.Phone);
            if (visual.PhoneShadow != null) Destroy(visual.PhoneShadow.gameObject);
            if (visual.Aura != null) Destroy(visual.Aura.gameObject);
            foreach (Transform spark in visual.Sparks) if (spark != null) Destroy(spark.gameObject);
            people.Remove(person);
        }
    }

    internal void PresentPlayer(NetworkFox player, bool small)
    {
        if (solid == null) return;
        if (!people.TryGetValue(player, out PlayerPresentation visual))
        {
            visual = new PlayerPresentation { Phone = CreatePhone(player.transform.position), PhoneShadow = CreatePhoneShadow(),
                Scale = player.CombatAnimator.Artwork.transform.localScale, Sparks = new Transform[64] };
            var shard = new MapGeometry();
            shard.Tile(new Rect(-.045f, -.045f, .09f, .09f), 0f, new Color32(165, 245, 223, 255));
            GameObject template = Draw("重聚粒子", shard, Vector3.zero, true);
            for (int i = 0; i < visual.Sparks.Length; i++)
                visual.Sparks[i] = Instantiate(template, transform).transform;
            template.SetActive(false);
            var aura = new GameObject("角色机制光环", typeof(LineRenderer));
            aura.transform.SetParent(transform, false);
            visual.Aura = aura.GetComponent<LineRenderer>();
            visual.Aura.sharedMaterial = glow;
            visual.Aura.positionCount = 40;
            visual.Aura.loop = true;
            visual.Aura.startWidth = visual.Aura.endWidth = .035f;
            people[player] = visual;
        }
        float phoneHeight = player.ChallengeElevation + 1.05f + Mathf.Sin(Time.unscaledTime * 2f) * .06f;
        Vector3 phoneGround = player.transform.position + new Vector3(.76f, -.06f, 0f);
        visual.Phone.transform.position = phoneGround + Vector3.back * phoneHeight;
        if (Camera.main is Camera camera) visual.Phone.transform.rotation = camera.transform.rotation;
        visual.Phone.GetComponent<MeshFilter>().sharedMesh = phoneFrames[(int)(Time.unscaledTime * 2.5f) % 2];
        visual.Phone.SetActive(player.ChallengeState.Phase == 0);
        UpdatePhoneShadow(visual, player, phoneGround, phoneHeight);
        player.CombatAnimator.Artwork.transform.localScale = visual.Scale * (small ? .55f : 1f);
        bool lit = player.ChallengeMechanismActive(ChallengeMechanism.Light);
        bool shield = player.ChallengeMechanismActive(ChallengeMechanism.Shield);
        visual.Aura.enabled = lit || shield;
        if (visual.Aura.enabled)
        {
            Color tint = shield ? new Color32(169, 175, 255, 220) : new Color32(255, 232, 151, 240);
            visual.Aura.startColor = visual.Aura.endColor = tint;
            float size = shield ? .8f : 1.1f + Mathf.Sin(Time.unscaledTime * 2f) * .08f;
            for (int i = 0; i < 40; i++)
            {
                float angle = i * Mathf.PI * 2f / 40f;
                visual.Aura.SetPosition(i, player.transform.position + new Vector3(Mathf.Cos(angle) * size,
                    Mathf.Sin(angle) * size, -player.ChallengeElevation - (shield ? .5f : .03f)));
            }
        }
        double since = player.NetworkManager.ServerTime.Time - player.ChallengeState.Since;
        bool reform = player.ChallengeState.Phase == 2;
        bool falling = player.ChallengeState.Phase == 1;
        for (int i = 0; i < visual.Sparks.Length; i++)
        {
            Transform spark = visual.Sparks[i];
            spark.gameObject.SetActive(reform || falling);
            if (!reform && !falling) continue;
            float t = Mathf.Clamp01((float)since / (reform ? .9f : 1.15f));
            float angle = i * 2.39996f + t * 2.5f;
            float radius = (reform ? 1f - t : t) * (1f + i % 7 * .3f);
            spark.position = player.transform.position + new Vector3(Mathf.Cos(angle) * radius,
                Mathf.Sin(angle) * radius, -.5f - (i % 9) * .16f * (reform ? 1f - t : 1f));
            spark.localScale = Vector3.one * (reform ? Mathf.Lerp(.4f, 1f, t) : 1f - t * .8f);
        }
    }

    internal void ShowFoxClaw(FoxAnimator fox, Vector2 direction, float reach, float angle)
    {
        if (solid == null) return;
        foxClawEffects ??= new TrialCombatEffects(transform);
        foxClawEffects.FoxClaw(fox, direction, reach, angle);
    }

    private void OnDestroy()
    {
        if (Active == this) Active = null;
        foreach (Mesh mesh in meshes) if (mesh != null) Destroy(mesh);
        if (solid != null) Destroy(solid);
        if (groveParticles != null) Destroy(groveParticles);
        if (glow != null) Destroy(glow);
        if (terrainMaterial != null) Destroy(terrainMaterial);
        if (mistMaterial != null) Destroy(mistMaterial);
        if (entranceHud != null) Destroy(entranceHud.gameObject);
        hud?.Dispose();
        foxClawEffects?.Dispose();
    }
}
