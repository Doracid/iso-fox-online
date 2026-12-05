using UnityEngine;
using UnityEngine.UI;

public sealed partial class FormWorkshop
{
    private RectTransform skillsRoot;
    private RectTransform skillBarLayer;
    private SkillCooldownBar meleeBar;
    private SkillCooldownBar rangedBar;
    private SkillChargeBar chargeBar;

    private void CreateSkillBars()
    {
        if (skillsRoot != null)
        {
            skillsRoot.gameObject.SetActive(false);
            Destroy(skillsRoot.gameObject);
        }

        skillsRoot = Rect("Skill cooldowns", root, Vector2.zero, Vector2.zero);
        skillsRoot.SetAsFirstSibling();
        skillsRoot.anchorMin = Vector2.zero;
        skillsRoot.anchorMax = Vector2.one;
        skillsRoot.offsetMin = skillsRoot.offsetMax = Vector2.zero;
        skillBarLayer = Rect("Character cooldowns", skillsRoot, Vector2.zero, Vector2.zero);
        meleeBar = new SkillCooldownBar(skillBarLayer, "Left skill");
        rangedBar = new SkillCooldownBar(skillBarLayer, "Right skill");
        chargeBar = new SkillChargeBar(skillsRoot);
    }

    private void UpdateSkillBars()
    {
        if (meleeBar == null)
            CreateSkillBars();

        bool legacy = player.UsesLegacyTrialAttacks;
        FormCombat combat = player.EquippedCombat;
        double now = player.ArenaTime;
        bool charging = player.TryGetChargeProgress(out float progress, out float minimum);
        chargeBar.Update(charging, progress, minimum);
        if (combat?.WorkshopSkills is FormAttack[] skills)
        {
            meleeBar.Update(skills[0] != null || skills[1] != null, player.GetSkillCooldown(false), now);
            rangedBar.Update(skills[2] != null || skills[3] != null, player.GetSkillCooldown(true), now);
            return;
        }
        meleeBar.Update(legacy || combat?.melee?.enabled == true, player.GetSkillCooldown(false), now);
        rangedBar.Update(legacy || combat?.ranged?.enabled == true, player.GetSkillCooldown(true), now);
    }

    private void LayoutSkillBars()
    {
        if (skillBarLayer == null || (!meleeBar.Visible && !rangedBar.Visible && !chargeBar.Charging))
            return;

        if (trialCamera == null)
            trialCamera = Camera.main;
        SpriteRenderer artwork = player.CombatAnimator.Artwork;
        if (trialCamera == null || artwork == null || !artwork.enabled || artwork.sprite == null
            || !artwork.gameObject.activeInHierarchy)
        {
            skillBarLayer.gameObject.SetActive(false);
            chargeBar.Hide();
            return;
        }

        Bounds bounds = artwork.localBounds;
        Transform art = artwork.transform;
        Vector3 center = trialCamera.WorldToScreenPoint(art.TransformPoint(bounds.center));
        Vector3 edge = trialCamera.WorldToScreenPoint(art.TransformPoint(bounds.center + Vector3.right * bounds.extents.x));
        if (center.z <= 0f || !trialCamera.pixelRect.Contains(center)
            || !RectTransformUtility.ScreenPointToLocalPointInRectangle(skillsRoot, center, null, out Vector2 localCenter)
            || !RectTransformUtility.ScreenPointToLocalPointInRectangle(skillsRoot, edge, null, out Vector2 localEdge))
        {
            skillBarLayer.gameObject.SetActive(false);
            chargeBar.Hide();
            return;
        }

        skillBarLayer.gameObject.SetActive(true);
        float offset = Mathf.Max(17f, Mathf.Abs(localEdge.x - localCenter.x)) + 7f;
        skillBarLayer.anchoredPosition = localCenter;
        meleeBar.Position(-offset);
        rangedBar.Position(offset);
        Vector3 foot = trialCamera.WorldToScreenPoint(art.TransformPoint(
            new Vector3(bounds.center.x, bounds.min.y, bounds.center.z)));
        if (chargeBar.Charging && RectTransformUtility.ScreenPointToLocalPointInRectangle(skillsRoot, foot, null, out Vector2 localFoot))
            chargeBar.Place(new Vector2(localCenter.x, localFoot.y - 10f));
        else
            chargeBar.Hide();
    }

    private sealed class SkillChargeBar
    {
        private const float FillWidth = 60f;
        private static readonly Color32 Track = new(17, 25, 38, 233);
        private static readonly Color32 Frame = new(116, 93, 56, 255);
        private static readonly Color32 Charge = new(238, 171, 80, 255);
        private static readonly Color32 Full = new(255, 230, 150, 255);
        private readonly RectTransform bar, tick;
        private readonly Image fill;
        internal bool Charging { get; private set; }

        internal SkillChargeBar(Transform parent)
        {
            bar = Rect("脚下蓄力", parent, new Vector2(64f, 8f), Vector2.zero);
            Image frame = bar.gameObject.AddComponent<Image>();
            frame.color = Frame;
            frame.raycastTarget = false;
            Piece("蓄力底", new Vector2(FillWidth, 5f), Vector2.zero, Track);
            fill = Piece("蓄力进度", new Vector2(0f, 5f), Vector2.left * FillWidth * .5f, Charge);
            fill.rectTransform.pivot = new Vector2(0f, .5f);
            tick = Piece("长按生效位置", new Vector2(1f, 5f), Vector2.zero, new Color32(247, 237, 209, 186)).rectTransform;
            Hide();
        }

        private Image Piece(string name, Vector2 size, Vector2 position, Color color)
        {
            var image = Rect(name, bar, size, position).gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        internal void Update(bool charging, float progress, float minimum)
        {
            Charging = charging;
            if (!charging) { Hide(); return; }
            fill.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, FillWidth * progress);
            fill.color = progress >= 1f ? Full : Charge;
            bool showTick = minimum > .01f && minimum < .99f;
            tick.gameObject.SetActive(showTick);
            if (showTick) tick.anchoredPosition = new Vector2((minimum - .5f) * FillWidth, 0f);
        }

        internal void Place(Vector2 position)
        {
            bar.anchoredPosition = position;
            bar.gameObject.SetActive(true);
        }

        internal void Hide() => bar.gameObject.SetActive(false);
    }

    private sealed class SkillCooldownBar
    {
        private const float FillHeight = 30f;
        private const float EmphasisTime = .10f;
        private const float FadeTime = .23f;
        private static readonly Color32 Border = new(17, 58, 51, 180);
        private static readonly Color32 Charging = new(109, 238, 191, 150);
        private static readonly Color32 Ready = new(219, 255, 213, 190);
        private readonly RectTransform bar;
        private readonly CanvasGroup opacity;
        private readonly Image fill;

        internal bool Visible => bar.gameObject.activeSelf;

        internal SkillCooldownBar(Transform parent, string name)
        {
            bar = Rect(name, parent, new Vector2(8, 34), Vector2.zero);
            opacity = bar.gameObject.AddComponent<CanvasGroup>();
            opacity.blocksRaycasts = false;
            opacity.interactable = false;
            BarImage(bar, "Left edge", new Vector2(1.3f, 34), new Vector2(-3.35f, 0)).color = Border;
            BarImage(bar, "Right edge", new Vector2(1.3f, 34), new Vector2(3.35f, 0)).color = Border;
            BarImage(bar, "Top edge", new Vector2(6.7f, 1.3f), new Vector2(0, 16.35f)).color = Border;
            BarImage(bar, "Bottom edge", new Vector2(6.7f, 1.3f), new Vector2(0, -16.35f)).color = Border;
            fill = BarImage(bar, "Cooldown", new Vector2(4.8f, 0), new Vector2(0, -FillHeight / 2f));
            fill.rectTransform.pivot = new Vector2(.5f, 0);
            bar.gameObject.SetActive(false);
        }

        private static Image BarImage(Transform parent, string name, Vector2 size, Vector2 point)
        {
            Image image = Rect(name, parent, size, point).gameObject.AddComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        internal void Position(float x) => bar.anchoredPosition = new Vector2(x, 0);

        internal void Update(bool available, SkillCooldown cooldown, double now)
        {
            float sinceReady = (float)(now - (cooldown.StartedAt + cooldown.Duration));
            bool visible = available && cooldown.Duration > 0f && sinceReady < EmphasisTime + FadeTime;
            if (visible != Visible)
                bar.gameObject.SetActive(visible);
            if (!visible)
                return;

            float progress = cooldown.Progress(now);
            float emphasis = progress >= 1f ? 1f - Mathf.Clamp01(sinceReady / EmphasisTime) : 0f;
            opacity.alpha = 1f - Mathf.Clamp01((sinceReady - EmphasisTime) / FadeTime);
            bar.localScale = new Vector3(1f + .3f * emphasis, 1f, 1f);
            fill.color = Color.Lerp(Charging, Ready, emphasis);
            fill.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, FillHeight * progress);
        }
    }
}
