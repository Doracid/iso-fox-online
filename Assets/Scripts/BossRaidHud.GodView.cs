using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed partial class BossRaidHud
{
    // Boss God's-Eye real-time tactical deployment state (Playing phase)
    private readonly List<BossTacticalSlot> bossTacticalSlots = new();
    private bool bossAutoCast;
    private int selectedBossSlotId;
    private bool bossOrderMinionMode;
    private Rect lastBossTacticalBarRect;
    private bool bossDraggingMoveDir;
    private Vector2 bossDragStartWorld;
    private Vector2 bossHoverWorld;
    private bool bossHoverValid;
    private LineRenderer bossReticleRing, bossReticleCrossH, bossReticleCrossV, bossReticleArrow;
    private Material bossReticleMat;

    // Pooled LineRenderers for P1-5 Telegraphs, P1-2 Downed Rescues, and P2-2 Hero Pings
    private readonly List<LineRenderer> overlayRings = new();
    private readonly List<LineRenderer> overlayArrows = new();

    private void DestroyGodViewVisuals()
    {
        if (bossReticleRing != null) Destroy(bossReticleRing.gameObject);
        if (bossReticleCrossH != null) Destroy(bossReticleCrossH.gameObject);
        if (bossReticleCrossV != null) Destroy(bossReticleCrossV.gameObject);
        if (bossReticleArrow != null) Destroy(bossReticleArrow.gameObject);
        for (int i = 0; i < overlayRings.Count; i++)
            if (overlayRings[i] != null) Destroy(overlayRings[i].gameObject);
        for (int i = 0; i < overlayArrows.Count; i++)
            if (overlayArrows[i] != null) Destroy(overlayArrows[i].gameObject);
        overlayRings.Clear();
        overlayArrows.Clear();
        if (bossReticleMat != null) Destroy(bossReticleMat);
    }

    internal static void ReceiveBossTacticalSlots(BossTacticalSlot[] slots, bool autoCast)
    {
        if (activeInstance == null) return;
        activeInstance.bossTacticalSlots.Clear();
        if (slots != null)
            activeInstance.bossTacticalSlots.AddRange(slots);
        activeInstance.bossAutoCast = autoCast;

        bool kept = false;
        for (int i = 0; i < activeInstance.bossTacticalSlots.Count; i++)
        {
            if (activeInstance.bossTacticalSlots[i].Id == activeInstance.selectedBossSlotId
                && activeInstance.bossTacticalSlots[i].Remaining > 0)
            {
                kept = true;
                break;
            }
        }
        if (!kept)
        {
            activeInstance.selectedBossSlotId = 0;
            for (int i = 0; i < activeInstance.bossTacticalSlots.Count; i++)
            {
                if (activeInstance.bossTacticalSlots[i].Remaining > 0)
                {
                    activeInstance.selectedBossSlotId = activeInstance.bossTacticalSlots[i].Id;
                    break;
                }
            }
        }
    }

    private bool TryGetSelectedBossSlot(out BossTacticalSlot slot)
    {
        for (int i = 0; i < bossTacticalSlots.Count; i++)
        {
            if (bossTacticalSlots[i].Id == selectedBossSlotId && bossTacticalSlots[i].Remaining > 0)
            {
                slot = bossTacticalSlots[i];
                return true;
            }
        }
        slot = default;
        return false;
    }

    private bool IsPointerOverBossHud()
    {
        Vector2 guiMouse = new(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
        if (lastBossTacticalBarRect.width > 0f && lastBossTacticalBarRect.Contains(guiMouse)) return true;
        float bannerW = Mathf.Min(920f, Screen.width - 32f);
        Rect topBanner = new(Screen.width * .5f - bannerW * .5f, 10f, bannerW, 74f);
        if (topBanner.Contains(guiMouse)) return true;
        return UnityEngine.EventSystems.EventSystem.current != null
            && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject();
    }

    private static bool TryScreenToArenaPlane(Camera cam, out Vector2 world)
    {
        world = default;
        if (cam == null) return false;
        Ray ray = cam.ScreenPointToRay(Input.mousePosition);
        if (Mathf.Abs(ray.direction.z) < 0.0001f) return false;
        float t = -ray.origin.z / ray.direction.z;
        Vector3 hit = ray.origin + ray.direction * t;
        world = new Vector2(hit.x, hit.y);
        return true;
    }

    private void EnsureBossReticle()
    {
        if (bossReticleRing != null) return;
        Shader shader = Shader.Find("Sprites/Default");
        bossReticleMat = shader != null ? new Material(shader) : null;
        bossReticleRing = CreateReticleLine("BossReticleRing", 49, loop: true, width: .12f);
        bossReticleCrossH = CreateReticleLine("BossReticleCrossH", 2, loop: false, width: .08f);
        bossReticleCrossV = CreateReticleLine("BossReticleCrossV", 2, loop: false, width: .08f);
        bossReticleArrow = CreateReticleLine("BossReticleArrow", 4, loop: false, width: .14f);
    }

    private LineRenderer CreateReticleLine(string goName, int count, bool loop, float width)
    {
        var go = new GameObject(goName);
        go.transform.SetParent(transform, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.loop = loop;
        lr.positionCount = count;
        lr.startWidth = lr.endWidth = width;
        lr.sortingOrder = 18;
        if (bossReticleMat != null) lr.sharedMaterial = bossReticleMat;
        lr.enabled = false;
        return lr;
    }

    private LineRenderer AcquireOverlayRing(int index)
    {
        EnsureBossReticle();
        while (overlayRings.Count <= index)
            overlayRings.Add(CreateReticleLine($"RaidOverlayRing_{overlayRings.Count}", 37, loop: true, width: .10f));
        return overlayRings[index];
    }

    private LineRenderer AcquireOverlayArrow(int index)
    {
        EnsureBossReticle();
        while (overlayArrows.Count <= index)
            overlayArrows.Add(CreateReticleLine($"RaidOverlayArrow_{overlayArrows.Count}", 4, loop: false, width: .12f));
        return overlayArrows[index];
    }

    private void SetBossReticleVisible(bool visible, bool showArrow = false)
    {
        if (bossReticleRing != null) bossReticleRing.enabled = visible;
        if (bossReticleCrossH != null) bossReticleCrossH.enabled = visible;
        if (bossReticleCrossV != null) bossReticleCrossV.enabled = visible;
        if (bossReticleArrow != null) bossReticleArrow.enabled = visible && showArrow;
    }

    // P2-2: Hero presses G to ping mouse location for all teammates
    private void UpdateHeroPingInput(NetworkFox local, bool typing)
    {
        if (local == null || typing || arena == null) return;
        ArenaRound round = arena.Round;
        if (round.GameMode != ArenaGameMode.BossRaid || round.Phase != ArenaPhase.Playing) return;
        if (local.ArenaTeam != 1 || !local.InMatchArena) return;
        if (!Input.GetKeyDown(KeyCode.G)) return;
        if (TryScreenToArenaPlane(Camera.main, out Vector2 world))
            local.HeroPingServerRpc(world);
    }

    // Renders P1-5 Calamity Telegraphs, P1-2 Downed Rescue Progress Rings, and P2-2 Hero Ping Rings
    private void UpdateWorldOverlayLines()
    {
        float now = Time.unscaledTime;
        for (int i = activeTelegraphs.Count - 1; i >= 0; i--)
            if (now >= activeTelegraphs[i].ExpiresAt) activeTelegraphs.RemoveAt(i);
        for (int i = activeHeroPings.Count - 1; i >= 0; i--)
            if (now >= activeHeroPings[i].ExpiresAt) activeHeroPings.RemoveAt(i);

        int ringIdx = 0;
        int arrowIdx = 0;
        const float z = -0.16f;

        // 1. P1-5 Calamity Telegraphs (pulsing red ring + direction arrow for moving fields)
        for (int i = 0; i < activeTelegraphs.Count; i++)
        {
            ActiveTelegraph t = activeTelegraphs[i];
            float progress = 1f - Mathf.Clamp01((t.ExpiresAt - now) / t.Duration);
            LineRenderer lr = AcquireOverlayRing(ringIdx++);
            lr.enabled = true;
            lr.loop = true;
            lr.positionCount = 37;
            Color col = new Color(1f, 0.22f, 0.22f, 0.55f + 0.45f * progress);
            lr.startColor = lr.endColor = col;
            lr.startWidth = lr.endWidth = 0.08f + 0.09f * progress;
            for (int s = 0; s <= 36; s++)
            {
                float a = s * (Mathf.PI * 2f / 36f);
                lr.SetPosition(s, new Vector3(t.Position.x + Mathf.Cos(a) * t.Radius, t.Position.y + Mathf.Sin(a) * t.Radius, z));
            }
            if (t.IsMoving && t.Direction.sqrMagnitude > .01f)
            {
                LineRenderer arr = AcquireOverlayArrow(arrowIdx++);
                arr.enabled = true;
                Vector2 dir = t.Direction.normalized;
                Vector2 tip = t.Position + dir * Mathf.Max(2.2f, t.Radius * 1.15f);
                Vector2 perp = new(-dir.y, dir.x);
                arr.startColor = arr.endColor = new Color(1f, 0.78f, 0.22f, 0.95f);
                arr.SetPosition(0, new Vector3(t.Position.x, t.Position.y, z));
                arr.SetPosition(1, new Vector3(tip.x, tip.y, z));
                arr.SetPosition(2, new Vector3(tip.x - dir.x * .45f + perp.x * .30f, tip.y - dir.y * .45f + perp.y * .30f, z));
                arr.SetPosition(3, new Vector3(tip.x - dir.x * .45f - perp.x * .30f, tip.y - dir.y * .45f - perp.y * .30f, z));
            }
        }

        // 2. P1-2 Downed Hero Rescue Rings (amber outer ring + green progress arc)
        for (int i = 0; i < downedMarkers.Count; i++)
        {
            RaidDownedMarker m = downedMarkers[i];
            LineRenderer outer = AcquireOverlayRing(ringIdx++);
            outer.enabled = true;
            outer.loop = true;
            outer.positionCount = 37;
            outer.startColor = outer.endColor = m.AlreadyRescued
                ? new Color(0.55f, 0.55f, 0.60f, 0.45f)
                : new Color(1f, 0.78f, 0.25f, 0.85f);
            outer.startWidth = outer.endWidth = 0.08f;
            float r = RaidRules.RescueRange;
            for (int s = 0; s <= 36; s++)
            {
                float a = s * (Mathf.PI * 2f / 36f);
                outer.SetPosition(s, new Vector3(m.Position.x + Mathf.Cos(a) * r, m.Position.y + Mathf.Sin(a) * r, z));
            }

            if (!m.AlreadyRescued && m.Progress > 0.01f)
            {
                LineRenderer prog = AcquireOverlayRing(ringIdx++);
                prog.enabled = true;
                prog.loop = false;
                int steps = Mathf.Clamp(Mathf.CeilToInt(36 * m.Progress), 2, 36);
                prog.positionCount = steps + 1;
                prog.startColor = prog.endColor = new Color(0.28f, 1f, 0.58f, 0.98f);
                prog.startWidth = prog.endWidth = 0.14f;
                float inner = r * 0.86f;
                for (int s = 0; s <= steps; s++)
                {
                    float frac = (s / (float)steps) * m.Progress;
                    float a = Mathf.PI * 0.5f - frac * Mathf.PI * 2f;
                    prog.SetPosition(s, new Vector3(m.Position.x + Mathf.Cos(a) * inner, m.Position.y + Mathf.Sin(a) * inner, z - 0.02f));
                }
            }
        }

        // 3. P2-2 Hero Team Ping Rings (cyan pulsing ring)
        for (int i = 0; i < activeHeroPings.Count; i++)
        {
            ActiveHeroPing p = activeHeroPings[i];
            float remain = Mathf.Clamp01((p.ExpiresAt - now) / 2.0f);
            float rad = 0.65f + (1f - remain) * 0.85f;
            LineRenderer lr = AcquireOverlayRing(ringIdx++);
            lr.enabled = true;
            lr.loop = true;
            lr.positionCount = 37;
            lr.startColor = lr.endColor = new Color(0.25f, 0.92f, 1f, remain);
            lr.startWidth = lr.endWidth = 0.10f;
            for (int s = 0; s <= 36; s++)
            {
                float a = s * (Mathf.PI * 2f / 36f);
                lr.SetPosition(s, new Vector3(p.Position.x + Mathf.Cos(a) * rad, p.Position.y + Mathf.Sin(a) * rad, z));
            }
        }

        for (int i = ringIdx; i < overlayRings.Count; i++)
            if (overlayRings[i] != null) overlayRings[i].enabled = false;
        for (int i = arrowIdx; i < overlayArrows.Count; i++)
            if (overlayArrows[i] != null) overlayArrows[i].enabled = false;
    }

    private void DrawWorldOverlayLabels()
    {
        Camera cam = Camera.main;
        if (cam == null) return;

        for (int i = 0; i < activeTelegraphs.Count; i++)
        {
            ActiveTelegraph t = activeTelegraphs[i];
            DrawWorldTag(cam, t.Position + new Vector2(0f, t.Radius * 0.4f), $"⚠ {t.Label}", new Color(1f, 0.38f, 0.35f));
        }
        for (int i = 0; i < downedMarkers.Count; i++)
        {
            RaidDownedMarker m = downedMarkers[i];
            string txt = m.AlreadyRescued ? "本轮已救过"
                : m.Progress > 0.01f ? $"救援中 {Mathf.RoundToInt(m.Progress * 100f)}%" : "站入圈内5秒救援";
            Color col = m.AlreadyRescued ? new Color(0.7f, 0.7f, 0.75f) : new Color(0.42f, 1f, 0.62f);
            DrawWorldTag(cam, m.Position + new Vector2(0f, 1.1f), txt, col);
        }
        for (int i = 0; i < activeHeroPings.Count; i++)
        {
            ActiveHeroPing p = activeHeroPings[i];
            DrawWorldTag(cam, p.Position + new Vector2(0f, 0.9f), $"◆ {p.Sender} 标记", new Color(0.35f, 0.95f, 1f));
        }
    }

    private void DrawWorldTag(Camera cam, Vector2 worldPos, string text, Color color)
    {
        Vector3 sc = cam.WorldToScreenPoint(new Vector3(worldPos.x, worldPos.y, 0f));
        if (sc.z <= 0f) return;
        Rect r = new(sc.x - 110f, Screen.height - sc.y - 12f, 220f, 24f);
        GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, floatingShadowStyle);
        floatingTagStyle.normal.textColor = color;
        GUI.Label(r, text, floatingTagStyle);
    }

    private void UpdateBossGodViewAndReticle(NetworkFox local, bool typing)
    {
        ArenaRound round = arena != null ? arena.Round : default;
        bool isBoss = local != null && local.InMatchArena && arena != null
            && arena.IsBossPlayer(local)
            && round.GameMode == ArenaGameMode.BossRaid
            && round.Phase is ArenaPhase.RaidPrep or ArenaPhase.Playing;
        bool godViewCamera = isBoss && !local.IsRaidBossIncarnated;

        if (!isBoss)
        {
            BossCameraPan = Vector2.zero;
            BossCameraZoom = 0.96f;
            bossDraggingMoveDir = false;
            bossHoverValid = false;
            bossOrderMinionMode = false;
            SetBossReticleVisible(false);
            return;
        }

        if (!godViewCamera)
        {
            BossCameraPan = Vector2.zero;
            BossCameraZoom = 0.96f;
        }
        else
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f && !IsPointerOverBossHud())
                BossCameraZoom = Mathf.Clamp(BossCameraZoom - scroll * 0.07f, 0.48f, 1.15f);

            Camera camPan = Camera.main;
            if (round.Phase == ArenaPhase.Playing && !typing)
            {
                float hx = (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow) ? 1f : 0f)
                         - (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow) ? 1f : 0f);
                float vy = (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow) ? 1f : 0f)
                         - (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow) ? 1f : 0f);
                if ((Mathf.Abs(hx) > .01f || Mathf.Abs(vy) > .01f) && camPan != null)
                {
                    Vector2 rightXY = new Vector2(camPan.transform.right.x, camPan.transform.right.y).normalized;
                    Vector2 upXY = new Vector2(camPan.transform.up.x, camPan.transform.up.y).normalized;
                    float panSpeed = 20f * BossCameraZoom;
                    Vector2 next = BossCameraPan + (rightXY * hx + upXY * vy) * (panSpeed * Time.unscaledDeltaTime);
                    BossCameraPan = new Vector2(
                        Mathf.Clamp(next.x, -ArenaMap.Width * .38f, ArenaMap.Width * .38f),
                        Mathf.Clamp(next.y, -ArenaMap.Height * .38f, ArenaMap.Height * .38f));
                }
                if (Input.GetKeyDown(KeyCode.Space))
                {
                    BossCameraPan = Vector2.zero;
                    BossCameraZoom = 0.96f;
                }
            }
        }

        if (round.Phase == ArenaPhase.Playing && !typing)
        {
            for (int k = 0; k < 9 && k < bossTacticalSlots.Count; k++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1 + k) && bossTacticalSlots[k].Remaining > 0)
                {
                    selectedBossSlotId = bossTacticalSlots[k].Id;
                    bossOrderMinionMode = false;
                    bossDraggingMoveDir = false;
                }
            }
        }

        if (round.Phase != ArenaPhase.Playing)
            lastBossTacticalBarRect = default;

        // When Boss is incarnated, only show/fire reticle if Boss explicitly picked a tactical card or order-minion mode;
        // left-click otherwise stays free for Boss body attacks!
        Camera cam = Camera.main;
        BossTacticalSlot activeSlot = default;
        bool hasSlot = !bossOrderMinionMode && !bossAutoCast && TryGetSelectedBossSlot(out activeSlot);
        bool canTarget = round.Phase == ArenaPhase.Playing && !typing && (bossOrderMinionMode || hasSlot);
        // If Boss is incarnated and has tactical slot selected, require Right-Click (or tactical click) only?
        // Actually per P1-1: "战术手牌栏保留，魔王一边移动一边点地图放剩余天灾" — when incarnated, use key [T] or click card to arm reticle, or use Middle/G/Left click when armed.
        // Better: when incarnated, allow deploying armed calamity/order via Left Click while card is selected, and clicking selected card again disarms it!
        if (!canTarget || cam == null || !Application.isFocused || (!bossDraggingMoveDir && IsPointerOverBossHud()))
        {
            bossHoverValid = false;
            if (!Input.GetMouseButton(0)) bossDraggingMoveDir = false;
            SetBossReticleVisible(false);
            return;
        }

        if (!TryScreenToArenaPlane(cam, out Vector2 rawWorld))
        {
            bossHoverValid = false;
            SetBossReticleVisible(false);
            return;
        }

        Rect field = ArenaMap.Field;
        Vector2 aim = new(
            Mathf.Clamp(rawWorld.x, field.xMin + .75f, field.xMax - .75f),
            Mathf.Clamp(rawWorld.y, field.yMin + .75f, field.yMax - .75f));
        bossHoverWorld = aim;
        bossHoverValid = true;

        EnsureBossReticle();
        const float z = -0.18f;

        if (bossOrderMinionMode)
        {
            Color colOrder = new Color(0.98f, 0.72f, 0.20f, 0.92f);
            bossReticleRing.startColor = bossReticleRing.endColor = colOrder;
            for (int i = 0; i <= 48; i++)
            {
                float a = i * (Mathf.PI * 2f / 48f);
                bossReticleRing.SetPosition(i, new Vector3(aim.x + Mathf.Cos(a) * 1.1f, aim.y + Mathf.Sin(a) * 1.1f, z));
            }
            bossReticleCrossH.startColor = bossReticleCrossH.endColor = colOrder;
            bossReticleCrossH.SetPosition(0, new Vector3(aim.x - 0.35f, aim.y, z));
            bossReticleCrossH.SetPosition(1, new Vector3(aim.x + 0.35f, aim.y, z));
            bossReticleCrossV.startColor = bossReticleCrossV.endColor = colOrder;
            bossReticleCrossV.SetPosition(0, new Vector3(aim.x, aim.y - 0.35f, z));
            bossReticleCrossV.SetPosition(1, new Vector3(aim.x, aim.y + 0.35f, z));
            SetBossReticleVisible(true, false);

            if (Input.GetMouseButtonDown(0))
            {
                local.BossBattleCommandServerRpc(1, 0, aim);
                bossOrderMinionMode = false;
            }
            return;
        }

        double now = arena.ArenaClock;
        bool onCooldown = activeSlot.CooldownUntil > now + .02d;
        bool isSummon = activeSlot.Kind == 0;
        bool standable = !isSummon || ArenaMap.CanStand(aim, ArenaMap.PlayerRadius);

        Vector2 ringCenter = bossDraggingMoveDir ? bossDragStartWorld : aim;
        float r = Mathf.Max(0.8f, activeSlot.Radius);
        Color col = onCooldown ? new Color(0.85f, 0.72f, 0.30f, 0.55f)
            : isSummon ? (standable ? new Color(0.35f, 0.95f, 0.65f, 0.92f) : new Color(1f, 0.75f, 0.32f, 0.85f))
            : new Color(1f, 0.34f, 0.38f, 0.94f);

        bossReticleRing.startColor = bossReticleRing.endColor = col;
        for (int i = 0; i <= 48; i++)
        {
            float a = i * (Mathf.PI * 2f / 48f);
            bossReticleRing.SetPosition(i, new Vector3(ringCenter.x + Mathf.Cos(a) * r, ringCenter.y + Mathf.Sin(a) * r, z));
        }
        float cross = Mathf.Min(.55f, r * .3f);
        bossReticleCrossH.startColor = bossReticleCrossH.endColor = col;
        bossReticleCrossH.SetPosition(0, new Vector3(ringCenter.x - cross, ringCenter.y, z));
        bossReticleCrossH.SetPosition(1, new Vector3(ringCenter.x + cross, ringCenter.y, z));
        bossReticleCrossV.startColor = bossReticleCrossV.endColor = col;
        bossReticleCrossV.SetPosition(0, new Vector3(ringCenter.x, ringCenter.y - cross, z));
        bossReticleCrossV.SetPosition(1, new Vector3(ringCenter.x, ringCenter.y + cross, z));

        bool showArrow = bossDraggingMoveDir && activeSlot.IsMoving;
        if (showArrow)
        {
            Vector2 delta = aim - bossDragStartWorld;
            Vector2 dir = delta.sqrMagnitude > .04f ? delta.normalized : Vector2.right;
            float len = Mathf.Clamp(delta.magnitude, 1.2f, 5.5f);
            Vector2 tip = bossDragStartWorld + dir * len;
            Vector2 perp = new(-dir.y, dir.x);
            bossReticleArrow.startColor = bossReticleArrow.endColor = new Color(1f, 0.86f, 0.32f, 0.96f);
            bossReticleArrow.SetPosition(0, new Vector3(bossDragStartWorld.x, bossDragStartWorld.y, z));
            bossReticleArrow.SetPosition(1, new Vector3(tip.x, tip.y, z));
            bossReticleArrow.SetPosition(2, new Vector3(tip.x - dir.x * .5f + perp.x * .35f, tip.y - dir.y * .5f + perp.y * .35f, z));
            bossReticleArrow.SetPosition(3, new Vector3(tip.x - dir.x * .5f - perp.x * .35f, tip.y - dir.y * .5f - perp.y * .35f, z));
        }
        SetBossReticleVisible(true, showArrow);

        if (onCooldown)
        {
            bossDraggingMoveDir = false;
            return;
        }

        if (activeSlot.IsMoving)
        {
            if (Input.GetMouseButtonDown(0))
            {
                bossDraggingMoveDir = true;
                bossDragStartWorld = aim;
            }
            else if (bossDraggingMoveDir && Input.GetMouseButtonUp(0))
            {
                bossDraggingMoveDir = false;
                Vector2 delta = aim - bossDragStartWorld;
                Vector2 dir = delta.magnitude >= .45f ? delta.normalized : Vector2.zero;
                local.BossDeployAtServerRpc(activeSlot.Id, bossDragStartWorld, dir);
            }
        }
        else if (Input.GetMouseButtonDown(0))
        {
            local.BossDeployAtServerRpc(activeSlot.Id, aim, Vector2.zero);
        }
    }

    private void DrawBossTacticalBar(ArenaRound round, NetworkFox local)
    {
        float barW = 840f, barH = 104f;
        Rect bar = new(Screen.width * .5f - barW * .5f, Screen.height - barH - 12f, barW, barH);
        lastBossTacticalBarRect = bar;
        GUI.Box(bar, GUIContent.none, boxStyle);
        GUILayout.BeginArea(new Rect(bar.x + 12f, bar.y + 8f, bar.width - 24f, bar.height - 16f));

        GUILayout.BeginHorizontal();
        string hint = local.IsRaidBossIncarnated
            ? $"魔王真身参战中 · 战场法力 {round.BossBattleMana}/{round.BossBattleManaMax} · 点击下方卡牌可瞄准施放天灾"
            : $"上帝视角操控 · 战场法力 {round.BossBattleMana}/{round.BossBattleManaMax}（WASD平移 · 滚轮缩放 · 1-9切牌）";
        GUILayout.Label(hint, smallLabelStyle);

        // P2-1 Battlefield Mana Commands
        GUI.enabled = round.BossBattleMana >= 1 && round.Orange > 0;
        if (GUILayout.Button(bossOrderMinionMode ? "取消指挥小怪" : "指挥小怪冲锋(1战蓝)",
            bossOrderMinionMode ? activeButtonStyle : buttonStyle, GUILayout.Width(134f), GUILayout.Height(24f)))
            bossOrderMinionMode = !bossOrderMinionMode;
        GUI.enabled = true;

        if (GUILayout.Button(bossAutoCast ? "自动释放：开" : "自动释放：关",
            bossAutoCast ? activeButtonStyle : buttonStyle, GUILayout.Width(116f), GUILayout.Height(24f)))
        {
            bossAutoCast = !bossAutoCast;
            local.BossSetAutoCastServerRpc(bossAutoCast);
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        if (bossTacticalSlots.Count == 0)
        {
            GUILayout.Label("本轮召唤物与范围天灾已全部部署完毕！", okStyle);
        }
        else
        {
            double now = arena.ArenaClock;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < bossTacticalSlots.Count; i++)
            {
                BossTacticalSlot s = bossTacticalSlots[i];
                bool depletedCalamity = s.Kind == 1 && s.Remaining == 0;
                if (depletedCalamity)
                {
                    GUI.enabled = round.BossBattleMana >= 2;
                    if (GUILayout.Button($"补1次·{s.Name}(2战蓝)", buttonStyle, GUILayout.Height(36f)))
                        local.BossBattleCommandServerRpc(2, s.Id, Vector2.zero);
                    GUI.enabled = true;
                    continue;
                }
                bool selected = s.Id == selectedBossSlotId && !bossAutoCast && !bossOrderMinionMode;
                string prefix = s.Kind == 0 ? "召唤" : "天灾";
                double cd = Math.Max(0d, s.CooldownUntil - now);
                string suffix = s.Kind == 0 ? "待落点" : (cd > .05d ? $"剩{s.Remaining} · {cd:0.0}s" : $"剩{s.Remaining}次");
                string text = $"[{i + 1}] {prefix}·{s.Name} ({suffix})";
                if (GUILayout.Button(text, selected ? activeButtonStyle : buttonStyle, GUILayout.Height(36f)))
                {
                    if (selected && local.IsRaidBossIncarnated)
                        selectedBossSlotId = 0; // Toggle off so left-click returns to Boss melee/ranged attacks
                    else
                    {
                        selectedBossSlotId = s.Id;
                        bossOrderMinionMode = false;
                        bossDraggingMoveDir = false;
                        if (bossAutoCast)
                        {
                            bossAutoCast = false;
                            local.BossSetAutoCastServerRpc(false);
                        }
                    }
                }
            }
            GUILayout.EndHorizontal();
        }

        GUILayout.EndArea();
    }

    private void DrawBossCursorHint()
    {
        if (!bossHoverValid) return;
        string hint;
        Color col;
        if (bossOrderMinionMode)
        {
            hint = "左键点击此处，指挥最近小怪冲锋（消耗 1 战场法力）";
            col = new Color(1f, 0.80f, 0.32f);
        }
        else if (TryGetSelectedBossSlot(out BossTacticalSlot slot))
        {
            double cd = Math.Max(0d, slot.CooldownUntil - arena.ArenaClock);
            hint = cd > .05d
                ? $"「{slot.Name}」冷却中 ({cd:0.0}s)"
                : slot.Kind == 0
                    ? $"左键点击此处生成「{slot.Name}」"
                    : slot.IsMoving
                        ? $"左键点击或拖拽方向释放「{slot.Name}」"
                        : $"左键点击此处释放「{slot.Name}」(半径 {slot.Radius:0.0})";
            col = cd > .05d ? new Color(1f, 0.80f, 0.36f)
                : slot.Kind == 0 ? new Color(0.45f, 1f, 0.72f) : new Color(1f, 0.45f, 0.45f);
        }
        else return;

        Vector2 guiMouse = new(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
        Rect r = new(guiMouse.x - 150f, guiMouse.y - 34f, 300f, 24f);
        GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), hint, floatingShadowStyle);
        floatingTagStyle.normal.textColor = col;
        GUI.Label(r, hint, floatingTagStyle);
    }
}
