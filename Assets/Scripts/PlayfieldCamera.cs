using System.Collections.Generic;
using System;
using UnityEngine;

[ExecuteAlways]
[DefaultExecutionOrder(80)]
[RequireComponent(typeof(Camera))]
public sealed class PlayfieldCamera : MonoBehaviour
{
    [SerializeField] private SpriteRenderer ground;
    [SerializeField] private SpriteRenderer trialGround;
    [SerializeField] private Vector2 framingSize;
    [SerializeField] private bool cityZoom;
    [SerializeField] private OverworldMap overworld;

    private Camera view;
    private Vector3 shakeOffset;
    private Quaternion? unshakenRotation;
    private float shakeDuration;
    private float shakeMagnitude;
    private double shakeUntil;
    private Transform playerTarget;
    private bool arenaView;
    private bool bossOverview;
    private Bounds bossOverviewBounds;
    private Vector2 bossPanOffset;
    private float bossZoomScale = 1f;
    private NetworkFox networkTarget;
    private Rect? staticBounds;
    private IReadOnlyList<Vector2> staticOutline;
    private float staticWidthFill, staticHeightFill;
    private bool AwayView => networkTarget != null && (networkTarget.IsInChallenge || networkTarget.InTdMatch || networkTarget.IsInSurvivalTrial);
    private bool CityView => cityZoom && !arenaView && !AwayView && !staticBounds.HasValue;

    internal void SetStaticBounds(Rect? area, float widthFill = .88f, float heightFill = .78f, IReadOnlyList<Vector2> outline = null)
    {
        ClearShake();
        staticBounds = area;
        staticOutline = outline;
        staticWidthFill = widthFill;
        staticHeightFill = heightFill;
        UpdateFraming();
    }

    private float cityZoomLevel;
    private float cityDepthOffset;
    private float defaultFarClip;
    private Color defaultBackground;

    internal event Action FramingUpdated;

    private void OnEnable()
    {
        view = GetComponent<Camera>();
        defaultFarClip = view.farClipPlane;
        defaultBackground = view.backgroundColor;
        UpdateFraming();
    }

    private void LateUpdate()
    {
        ClearShake();
        if (Application.isPlaying && CityView
            && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            cityZoomLevel = Mathf.Clamp(cityZoomLevel - Input.mouseScrollDelta.y * .105f, -.42f, 1f);
        UpdateFraming();
        ApplyShakeOffset();
        FramingUpdated?.Invoke();
    }

    private void ApplyShakeOffset()
    {
        if (!Application.isPlaying || Time.unscaledTimeAsDouble >= shakeUntil)
            return;

        float now = Time.unscaledTime * 42f;
        float weight = Mathf.Clamp01((float)(shakeUntil - Time.unscaledTimeAsDouble) / shakeDuration);
        Vector2 noise = new(Mathf.PerlinNoise(now, 5.2f) * 2f - 1f,
            Mathf.PerlinNoise(17.3f, now) * 2f - 1f);
        if (arenaView)
        {
            // Roll around the optical axis so hit feedback keeps the player centered.
            float roll = Mathf.Atan2(noise.x * shakeMagnitude * weight, view.orthographicSize) * Mathf.Rad2Deg;
            unshakenRotation = transform.rotation;
            transform.rotation = unshakenRotation.Value * Quaternion.AngleAxis(roll, Vector3.forward);
            return;
        }
        shakeOffset = GroundOffset(noise * (shakeMagnitude * weight));
        transform.position += shakeOffset;
    }

    internal void Shake(float magnitude, float duration)
    {
        if (magnitude <= 0f || duration <= 0f)
            return;

        double now = Time.unscaledTimeAsDouble;
        float remaining = (float)(shakeUntil - now);
        float current = shakeDuration > 0f ? shakeMagnitude * Mathf.Clamp01(remaining / shakeDuration) : 0f;
        // Ordinary hit sparks can arrive after the explosion event in the same frame.
        if (magnitude <= current && duration <= remaining)
            return;
        shakeMagnitude = Mathf.Max(magnitude, current);
        shakeDuration = duration;
        shakeUntil = now + duration;
    }

    internal void ShakeExplosion(Vector2 center, float radius, bool localCaster)
    {
        float proximity = playerTarget != null
            ? Mathf.InverseLerp(radius + 7f, radius * .5f, Vector2.Distance(playerTarget.position, center))
            : .6f;
        if (localCaster)
            proximity = Mathf.Max(proximity, .55f);
        float magnitude = Mathf.Lerp(.27f, .55f, Mathf.InverseLerp(.5f, 3f, radius)) * proximity;
        Shake(magnitude, .36f);
    }

    internal void FollowPlayer(Transform player, bool inArena = false)
    {
        if (playerTarget == player && arenaView == inArena && !bossOverview)
            return;
        ClearShake();
        bossOverview = false;
        playerTarget = player;
        networkTarget = player != null ? player.GetComponent<NetworkFox>() : null;
        arenaView = inArena;
        UpdateFraming();
        ApplyShakeOffset();
    }

    internal void SetBossOverview(Bounds bounds, Vector2 panOffset, float zoomScale)
    {
        ClearShake();
        arenaView = bossOverview = true;
        bossOverviewBounds = bounds;
        bossPanOffset = panOffset;
        bossZoomScale = Mathf.Clamp(zoomScale, .45f, 1.25f);
        SetCityDepth(0f);
        view.farClipPlane = defaultFarClip;
        view.backgroundColor = defaultBackground;
        UpdateFraming();
        ApplyShakeOffset();
    }

    private void OnDisable()
    {
        ClearShake();
        SetCityDepth(0f);
        if (cityZoom && view != null)
        {
            view.farClipPlane = defaultFarClip;
            view.backgroundColor = defaultBackground;
        }
    }

    private void ClearShake()
    {
        if (unshakenRotation.HasValue)
        {
            transform.rotation = unshakenRotation.Value;
            unshakenRotation = null;
        }
        if (shakeOffset != Vector3.zero)
        {
            transform.position -= shakeOffset;
            shakeOffset = Vector3.zero;
        }
    }

    private void UpdateFraming()
    {
        if ((!staticBounds.HasValue && ground == null) || view == null || view.aspect <= 0f)
            return;

        bool survivalView = !arenaView && !staticBounds.HasValue && networkTarget?.IsInSurvivalTrial == true;
        float flightProgress = survivalView ? networkTarget.TrialAscentProgress : 1f;
        float ascent = Mathf.SmoothStep(0f, 1f, flightProgress);
        if (Application.isPlaying)
        {
            overworld?.SetArenaView(arenaView, AwayView, survivalView);
            TrialCombatArena.FormArena?.PresentTrialDeck(flightProgress);
            if (survivalView)
                overworld?.PresentTrialSkyline(transform, networkTarget.CurrentTrialFlight, ascent,
                    Mathf.Max(0f, networkTarget.TrialFlightAge - NetworkFox.TrialAscentSeconds));
        }

        Vector3 right = transform.right;
        Vector3 up = transform.up;

        if (bossOverview)
        {
            Vector2 bh = ProjectedRange(bossOverviewBounds, right);
            Vector2 bv = ProjectedRange(bossOverviewBounds, up);
            float bHalfW = (bh.y - bh.x) * 0.5f;
            float bHalfH = (bv.y - bv.x) * 0.5f;
            // Frame the entire ArenaMap.Field with clean HUD breathing room, scaled by Boss zoom.
            view.orthographicSize = Mathf.Max(bHalfW / (view.aspect * 0.90f), bHalfH / 0.82f) * bossZoomScale;

            Vector3 targetCenter = bossOverviewBounds.center + new Vector3(bossPanOffset.x, bossPanOffset.y, 0f);
            Vector3 delta = targetCenter - transform.position;
            Vector2 bOffset = new(Vector3.Dot(delta, right), Vector3.Dot(delta, up));
            if (bOffset.sqrMagnitude > .00000001f)
                transform.position += GroundOffset(bOffset);
            return;
        }

        Bounds frame = staticBounds is Rect area ? new Bounds(area.center, area.size) : ground.bounds;
        if (!staticBounds.HasValue && framingSize.x > 0f && framingSize.y > 0f)
            frame.size = new Vector3(framingSize.x, framingSize.y, frame.size.z);
        Vector2 horizontal = ProjectedRange(frame, right, staticOutline);
        Vector2 vertical = ProjectedRange(frame, up, staticOutline);
        if (!staticBounds.HasValue && trialGround != null)
        {
            horizontal = Include(horizontal, ProjectedRange(trialGround.bounds, right));
            vertical = Include(vertical, ProjectedRange(trialGround.bounds, up));
        }
        float halfWidth = (horizontal.y - horizontal.x) * 0.5f;
        float halfHeight = (vertical.y - vertical.x) * 0.5f;
        view.orthographicSize = Mathf.Max(halfWidth / (view.aspect * (staticBounds.HasValue ? staticWidthFill : .82f)),
            halfHeight / (staticBounds.HasValue ? staticHeightFill : .68f));
        if (!staticBounds.HasValue && networkTarget?.IsInChallenge == true)
            view.orthographicSize = Mathf.Max(7.4f, 9.8f / view.aspect);
        if (survivalView)
            view.orthographicSize = Mathf.Lerp(view.orthographicSize, Mathf.Max(12.4f, 17.2f / view.aspect), ascent);
        float overview = 0f;
        if (CityView)
        {
            overview = Mathf.SmoothStep(0f, 1f, cityZoomLevel);
            Rect city = CapitalLayout.Field;
            Bounds bounds = overworld != null ? overworld.CitySceneryBounds : default;
            if (bounds.size.x <= 0f)
                bounds = new Bounds((Vector3)city.center + Vector3.back * 4f,
                    new Vector3(city.width + 7f, city.height + 7f, 8f));
            Vector2 cityWidth = ProjectedRange(bounds, right), cityHeight = ProjectedRange(bounds, up);
            float fullCity = Mathf.Max((cityWidth.y - cityWidth.x) / (1.92f * view.aspect),
                (cityHeight.y - cityHeight.x) / 1.86f);
            view.orthographicSize = Mathf.Lerp(view.orthographicSize, fullCity, Mathf.Max(cityZoomLevel, 0f))
                * (1f + Mathf.Min(cityZoomLevel, 0f));
        }
        Vector2 screenOffset;
        if (!staticBounds.HasValue && playerTarget != null)
        {
            Vector3 focus = Vector3.Lerp(playerTarget.position, (Vector3)CapitalLayout.Field.center + Vector3.back * 2f, overview);
            if (survivalView)
            {
                Vector3 arrival = Vector3.Lerp(CapitalLayout.SurvivalTrial.center, playerTarget.position, .22f) - up * 1.25f;
                focus = Vector3.Lerp(networkTarget.CurrentTrialFlight.Landing, arrival, ascent);
                focus += Vector3.back * (networkTarget.TrialHoverHeight * (1f - ascent));
            }
            Vector3 offset = focus - transform.position;
            screenOffset = new(Vector3.Dot(offset, right), Vector3.Dot(offset, up));
        }
        else
        {
            screenOffset = new((horizontal.x + horizontal.y) * .5f - Vector3.Dot(transform.position, right),
                (vertical.x + vertical.y) * .5f - Vector3.Dot(transform.position, up));
        }
        if (screenOffset.sqrMagnitude > .00000001f)
            transform.position += GroundOffset(screenOffset);

        if (cityZoom)
        {
            Bounds bounds = overworld != null ? overworld.CityVisualBounds : default;
            if (CityView && bounds.size.x > 0f)
                FitCityDepth(bounds);
            else
            {
                SetCityDepth(0f);
                view.farClipPlane = survivalView ? Mathf.Max(defaultFarClip, 180f) : defaultFarClip;
            }
            if (Application.isPlaying && !staticBounds.HasValue)
                view.backgroundColor = survivalView ? Color.Lerp(new Color32(15, 23, 42, 255), new Color32(17, 26, 49, 255), ascent)
                    : CityView ? new Color32(15, 23, 42, 255) : defaultBackground;
        }
    }

    private void FitCityDepth(Bounds bounds)
    {
        const float padding = 2f;
        Vector3 forward = transform.forward;
        Vector3 origin = transform.position + forward * cityDepthOffset;
        Vector2 depth = ProjectedRange(bounds, forward) - Vector2.one * Vector3.Dot(origin, forward);
        if (forward.z > .05f)
        {
            // Limit the depth range to the slice of the city's height that the orthographic viewport can see.
            float heightSpan = view.orthographicSize * (Mathf.Abs(transform.up.z) + Mathf.Abs(transform.right.z) * view.aspect);
            depth.x = Mathf.Max(depth.x, (bounds.min.z - origin.z - heightSpan) / forward.z);
            depth.y = Mathf.Min(depth.y, (bounds.max.z - origin.z + heightSpan) / forward.z);
        }
        float retreat = Mathf.Max(0f, view.nearClipPlane + padding - depth.x);
        SetCityDepth(retreat);
        view.farClipPlane = Mathf.Max(defaultFarClip, depth.y + retreat + padding);
    }

    private void SetCityDepth(float distance)
    {
        if (cityDepthOffset == distance) return;

        // Move both clipping planes without shifting the city on screen.
        transform.position -= transform.forward * (distance - cityDepthOffset);
        cityDepthOffset = distance;
    }

    private Vector3 GroundOffset(Vector2 projected)
    {
        // Invert the right/up projection restricted to the XY ground plane.
        Vector3 right = transform.right, up = transform.up;
        float determinant = right.x * up.y - right.y * up.x;
        if (Mathf.Abs(determinant) < .0001f)
            return Vector3.zero;
        return new Vector3(up.y * projected.x - right.y * projected.y,
            right.x * projected.y - up.x * projected.x, 0f) / determinant;
    }

    private static Vector2 ProjectedRange(Bounds bounds, Vector3 axis, IReadOnlyList<Vector2> outline = null)
    {
        if (outline != null && outline.Count > 0)
        {
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            for (int i = 0; i < outline.Count; i++)
            {
                float d = Vector2.Dot(outline[i], axis);
                min = Mathf.Min(min, d);
                max = Mathf.Max(max, d);
            }
            return new Vector2(min, max);
        }
        float center = Vector3.Dot(bounds.center, axis);
        float radius = Vector3.Dot(bounds.extents, new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)));
        return new Vector2(center - radius, center + radius);
    }

    private static Vector2 Include(Vector2 range, Vector2 extra)
        => new Vector2(Mathf.Min(range.x, extra.x), Mathf.Max(range.y, extra.y));
}
