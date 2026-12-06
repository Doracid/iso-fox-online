using UnityEngine;

internal sealed partial class ChallengeStage
{
    private Mesh[] phoneFrames;
    private Mesh phoneShadowMesh;
    private static readonly int PhoneShadowColor = Shader.PropertyToID("_Color");

    private MeshRenderer CreatePhoneShadow()
    {
        if (phoneShadowMesh == null)
        {
            var shadow = new MapGeometry();
            Color32 core = new(8, 12, 24, 100), inner = new(8, 12, 24, 64), edge = new(8, 12, 24, 0);
            const int segments = 24;
            for (int i = 0; i < segments; i++)
            {
                float first = i * Mathf.PI * 2f / segments, next = (i + 1) * Mathf.PI * 2f / segments;
                Vector3 a = new(Mathf.Cos(first) * .3f, Mathf.Sin(first) * .3f, 0);
                Vector3 b = new(Mathf.Cos(next) * .3f, Mathf.Sin(next) * .3f, 0);
                shadow.Triangle(Vector3.zero, a * .55f, b * .55f, core, inner, inner);
                shadow.Triangle(a * .55f, a, b, inner, edge, edge);
                shadow.Triangle(a * .55f, b, b * .55f, inner, edge, inner);
            }
            phoneShadowMesh = shadow.Build("魔女电话柔边阴影");
            meshes.Add(phoneShadowMesh);
        }
        var root = new GameObject("魔女电话 · 贴地阴影", typeof(MeshFilter), typeof(MeshRenderer));
        root.transform.SetParent(transform, false);
        root.GetComponent<MeshFilter>().sharedMesh = phoneShadowMesh;
        MeshRenderer shadowRenderer = root.GetComponent<MeshRenderer>();
        shadowRenderer.sharedMaterial = glow;
        return shadowRenderer;
    }

    private static void UpdatePhoneShadow(PlayerPresentation visual, NetworkFox player, Vector3 ground, float height)
    {
        Vector3 point = ground + GroundShadow.CastDirection * Mathf.Max(0f, height);
        Vector2 local = (Vector2)point - ChallengeLayout.Origin;
        bool hasGround = ChallengeLayout.Ground(local) || player.ChallengeBridgeActive && ChallengeLayout.GapBridge.Contains(local);
        visual.PhoneShadow.gameObject.SetActive(player.ChallengeState.Phase == 0 && hasGround);
        visual.PhoneShadow.transform.position = new Vector3(point.x, point.y, -.018f);
        visual.PhoneShadow.transform.localScale = Vector3.one * Mathf.Clamp(1f + (height - 1.05f) * .12f, .8f, 1.5f);
        visual.PhoneShadowTint.SetColor(PhoneShadowColor, new Color(1f, 1f, 1f, Mathf.Clamp01(1.05f / Mathf.Max(1.05f, height))));
        visual.PhoneShadow.SetPropertyBlock(visual.PhoneShadowTint);
    }

    private GameObject CreatePhone(Vector3 position)
    {
        if (phoneFrames == null)
        {
            phoneFrames = new Mesh[2];
            for (int frame = 0; frame < phoneFrames.Length; frame++)
            {
                phoneFrames[frame] = PhoneGeometry(frame).Build("魔女电话 · " + frame);
                meshes.Add(phoneFrames[frame]);
            }
        }
        var phone = new GameObject("漂浮的魔女电话", typeof(MeshFilter), typeof(MeshRenderer));
        phone.transform.SetParent(transform, false);
        phone.transform.position = position;
        phone.transform.localScale = Vector3.one * .6f;
        phone.GetComponent<MeshFilter>().sharedMesh = phoneFrames[0];
        phone.GetComponent<MeshRenderer>().sharedMaterial = glow;
        return phone;
    }

    private static MapGeometry PhoneGeometry(int frame)
    {
        var phone = new MapGeometry();
        Color32 outline = new(66, 48, 89, 255), violet = new(176, 151, 213, 255);
        Color32 shade = new(119, 92, 165, 255), cream = new(255, 232, 179, 255), gold = new(229, 185, 117, 255);
        PhonePatch(phone, new Rect(-.29f, -.26f, .58f, .08f), .035f, outline, 0);
        PhonePatch(phone, new Rect(-.34f, -.23f, .68f, .35f), .085f, outline, -.01f);
        PhonePatch(phone, new Rect(-.3f, -.19f, .6f, .28f), .065f, shade, -.02f);
        PhonePatch(phone, new Rect(-.28f, -.14f, .56f, .22f), .055f, violet, -.03f);
        PhonePatch(phone, new Rect(-.23f, .03f, .46f, .035f), .012f, new Color32(221, 206, 244, 255), -.04f);
        float tilt = frame == 0 ? -7f : 7f;
        PhonePatch(phone, new Rect(-.38f, .15f, .76f, .14f), .055f, outline, -.05f, tilt);
        PhonePatch(phone, new Rect(-.34f, .18f, .68f, .08f), .03f, cream, -.06f, tilt);
        for (int end = 0; end < 2; end++)
        {
            float x = end == 0 ? -.4f : .22f;
            PhonePatch(phone, new Rect(x, .045f, .18f, .23f), .06f, outline, -.07f, tilt);
            PhonePatch(phone, new Rect(x + .028f, .075f, .124f, .165f), .04f, gold, -.08f, tilt);
            PhonePatch(phone, new Rect(x + .035f, .15f, .11f, .08f), .025f, cream, -.09f, tilt);
        }
        float eyeHeight = frame == 0 ? .052f : .018f;
        PhonePatch(phone, new Rect(-.16f, -.025f, .038f, eyeHeight), .008f, outline, -.1f);
        PhonePatch(phone, new Rect(.122f, -.025f, .038f, eyeHeight), .008f, outline, -.1f);
        Color32 blush = new(240, 167, 189, 255), mint = new(182, 241, 218, 255);
        PhonePatch(phone, new Rect(-.23f, -.073f, .065f, .028f), .012f, blush, -.1f);
        PhonePatch(phone, new Rect(.165f, -.073f, .065f, .028f), .012f, blush, -.1f);
        phone.Triangle(new Vector3(-.075f, -.085f, -.11f), new Vector3(0, -.16f, -.11f), new Vector3(.075f, -.085f, -.11f), mint);
        PhonePatch(phone, new Rect(-.075f, -.09f, .078f, .055f), .025f, mint, -.11f);
        PhonePatch(phone, new Rect(-.003f, -.09f, .078f, .055f), .025f, mint, -.11f);
        float starX = frame == 0 ? .45f : -.45f, starY = frame == 0 ? .25f : .3f;
        phone.Quad(new Vector3(starX - .045f, starY, -.12f), new Vector3(starX, starY + .07f, -.12f),
            new Vector3(starX + .045f, starY, -.12f), new Vector3(starX, starY - .07f, -.12f), cream);
        return phone;
    }

    private static void PhonePatch(MapGeometry shape, Rect rect, float corner, Color color, float depth, float tilt = 0f)
    {
        Vector2[] points = { new(rect.xMin + corner, rect.yMin), new(rect.xMax - corner, rect.yMin),
            new(rect.xMax, rect.yMin + corner), new(rect.xMax, rect.yMax - corner),
            new(rect.xMax - corner, rect.yMax), new(rect.xMin + corner, rect.yMax),
            new(rect.xMin, rect.yMax - corner), new(rect.xMin, rect.yMin + corner) };
        Quaternion rotation = Quaternion.Euler(0, 0, tilt);
        Vector3 center = rotation * new Vector3(rect.center.x, rect.center.y, depth);
        for (int i = 0; i < points.Length; i++)
            shape.Triangle(center, rotation * new Vector3(points[i].x, points[i].y, depth),
                rotation * new Vector3(points[(i + 1) % points.Length].x, points[(i + 1) % points.Length].y, depth), color);
    }
}
