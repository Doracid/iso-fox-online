using UnityEngine;

internal sealed partial class ChallengeStage
{
    private GameObject woodFence;
    private Mesh woodFenceMesh;
    private Color32[] fenceColors, burnedFenceColors;
    private ParticleSystem fenceFire;
    private double shownFenceBurnAt;
    private float shownFenceChar = -1f;

    private void BuildFence()
    {
        var wood = new MapGeometry();
        const int planks = 45;
        float step = ChallengeLayout.Bounds.height / planks;
        for (int i = 0; i < planks; i++)
        {
            float y = ChallengeLayout.Bounds.yMin + (i + .5f) * step;
            float top = ChallengeLayout.FenceHeight - .24f + (i % 3 - 1) * .045f;
            Color color = Color.Lerp(new Color32(115, 72, 48, 255), new Color32(169, 119, 70, 255), i % 4 / 3f);
            Rect board = new(ChallengeLayout.FenceX - .15f, y - step * .42f, .3f, step * .84f);
            wood.Prism(board, 0f, top, color * 1.1f, color * .7f, color * .9f);
            Vector3 a = new(board.xMin, board.yMin, -top), b = new(board.xMin, board.yMax, -top);
            Vector3 peak = new(board.xMin, y, -ChallengeLayout.FenceHeight);
            wood.Triangle(a, b, peak, color * .92f);
            wood.Triangle(a + Vector3.right * board.width, peak + Vector3.right * board.width,
                b + Vector3.right * board.width, color * .75f);
            wood.Quad(a, peak, peak + Vector3.right * board.width, a + Vector3.right * board.width, color * 1.1f);
            wood.Quad(peak, b, b + Vector3.right * board.width, peak + Vector3.right * board.width, color);
        }
        for (int i = 0; i < 3; i++)
            wood.Prism(new Rect(ChallengeLayout.FenceX - .22f, ChallengeLayout.Bounds.yMin, .44f, ChallengeLayout.Bounds.height),
                .75f + i * 1.25f, .95f + i * 1.25f, new Color32(151, 104, 65, 255),
                new Color32(98, 64, 44, 255), new Color32(130, 85, 51, 255));
        for (int i = 0; i < 5; i++)
        {
            float y = Mathf.Lerp(ChallengeLayout.Bounds.yMin + .2f, ChallengeLayout.Bounds.yMax - .2f, i / 4f);
            Stone(wood, new Rect(ChallengeLayout.FenceX - .24f, y - .24f, .48f, .48f), 0, ChallengeLayout.FenceHeight,
                new Color32(119, 80, 53, 255));
        }
        woodFence = Draw("第二关 · 高木栅", wood, ChallengeLayout.Origin);
        woodFenceMesh = woodFence.GetComponent<MeshFilter>().sharedMesh;
        fenceColors = woodFenceMesh.colors32;
        burnedFenceColors = new Color32[fenceColors.Length];
        var shade = new MapGeometry();
        shade.Tile(new Rect(ChallengeLayout.FenceX - .35f, -8.8f, .7f, 17.6f), -.02f, new Color32(8, 12, 24, 65));
        Draw("木栅脚边阴影", shade, ChallengeLayout.Origin, true).transform.SetParent(woodFence.transform, true);

        var fire = new GameObject("木栅燃烧", typeof(ParticleSystem));
        fire.transform.SetParent(transform, false);
        fire.transform.position = (Vector3)ChallengeLayout.Origin + new Vector3(ChallengeLayout.FenceX - .24f, 0, -2f);
        fenceFire = fire.GetComponent<ParticleSystem>();
        fenceFire.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = fenceFire.main;
        main.playOnAwake = false;
        main.loop = false;
        main.duration = ChallengeLayout.FenceBurnSeconds;
        main.startLifetime = new ParticleSystem.MinMaxCurve(.3f, .7f);
        main.startSpeed = 0;
        main.startSize = new ParticleSystem.MinMaxCurve(.12f, .28f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, .32f, .06f), new Color(1f, .85f, .34f));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.useUnscaledTime = true;
        main.maxParticles = 300;
        var emission = fenceFire.emission;
        emission.rateOverTime = 210f;
        var shape = fenceFire.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(.45f, ChallengeLayout.Bounds.height, 3.8f);
        var velocity = fenceFire.velocityOverLifetime;
        velocity.enabled = true;
        velocity.space = ParticleSystemSimulationSpace.World;
        velocity.x = new ParticleSystem.MinMaxCurve(-.06f, .06f);
        velocity.y = new ParticleSystem.MinMaxCurve(-.06f, .06f);
        velocity.z = new ParticleSystem.MinMaxCurve(-2.5f, -1.2f);
        var size = fenceFire.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0, .5f), new Keyframe(.3f, 1f), new Keyframe(1, 0)));
        var renderer = fire.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = glow;
        renderer.sortingOrder = 3;
        fenceFire.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    private void PresentFence(NetworkFox player)
    {
        if (woodFence == null) return;
        double at = player != null && player.IsInChallenge ? player.ChallengeState.FenceBurnAt : 0d;
        float age = at > 0d ? Mathf.Max(0f, (float)(player.ArenaTime - at)) : 0f;
        float amount = at > 0d ? Mathf.Clamp01(age / ChallengeLayout.FenceBurnSeconds) : 0f;
        woodFence.SetActive(amount < 1f);
        if (shownFenceBurnAt != at)
        {
            shownFenceBurnAt = at;
            fenceFire.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            if (at > 0d && age < ChallengeLayout.FenceBurnSeconds)
            {
                var main = fenceFire.main;
                main.duration = Mathf.Max(.05f, ChallengeLayout.FenceBurnSeconds - age);
                fenceFire.Play();
            }
        }
        if (Mathf.Abs(shownFenceChar - amount) < .01f) return;
        shownFenceChar = amount;
        for (int i = 0; i < fenceColors.Length; i++)
        {
            Color color = Color.Lerp(fenceColors[i], new Color32(36, 27, 27, 255), amount * .9f);
            burnedFenceColors[i] = color;
        }
        woodFenceMesh.colors32 = burnedFenceColors;
    }
}
