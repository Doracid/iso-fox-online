using System;
using UnityEngine;

[DefaultExecutionOrder(10)]
[RequireComponent(typeof(Rigidbody2D))]
public sealed class FoxAnimator : MonoBehaviour
{
    public enum Facing { Down, DownRight, Right, UpRight, Up }

    private const float FoxShadowDiameter = 0.98f;
    [SerializeField] private Animator animator;

    private static readonly int[] IdleStates = StateHashes("Idle");
    private static readonly int[] RunStates = StateHashes("Run");

    private PlayerMovement movement;
    private NetworkFox networkFox;
    private float normalAnimatorSpeed;
    private MatchArena Presentation => networkFox != null && networkFox.InMatchArena ? MatchArena.Active : null;
    private double VisualNow => Presentation != null ? Presentation.VisualClock : Time.unscaledTimeAsDouble;
    private Rigidbody2D body;
    private SpriteRenderer artwork;
    private GroundShadow shadow;
    private int facing = (int)Facing.DownRight;
    private int activeState;
    private bool wasRunning;
    private FormAtlas form;
    private double formStartedAt;
    private FormAttack attack;
    private int attackFacing;
    private Vector2 attackDirection;
    private double attackStartedAt;
    private float attackTimeScale;
    private double attackHeldUntil;
    private Vector3 baseLocalPosition;
    private Vector3 clawOffset;
    private Vector3 elevationOffset;
    private Vector3 restingScale;
    private float restingAnimatorSpeed;
    private bool holdingClawPose;
    internal Quaternion ArtRotation => artwork.transform.rotation;
    internal SpriteRenderer Artwork => artwork;
    internal FormAtlas ShopForm => form;

    internal void SetElevationOffset(Vector3 localOffset)
    {
        elevationOffset = localOffset;
        if (artwork != null)
            artwork.transform.localPosition = baseLocalPosition + clawOffset + elevationOffset;
    }

    internal void SetBodyVisible(bool visible)
    {
        if (artwork != null)
            artwork.enabled = visible;
        shadow?.SetVisible(visible);
    }

    internal int AttackFacing(Vector2 direction)
    {
        Vector2 projected = ProjectAttackDirection(direction, ArtRotation);
        return ScreenDirection(projected.x, projected.y);
    }

    internal static Vector2 ProjectAttackDirection(Vector2 direction, Quaternion artRotation)
        => (Vector2)(Quaternion.Inverse(artRotation) * (Vector3)direction);

    internal Vector2 AttackOrigin(FormAttack skill, int direction)
    {
        Sprite pose = skill.Frame(direction, skill.eventFrame);
        Vector2 local = (skill.anchors[FormAttack.Row(direction)] * FormAtlas.Cell - pose.pivot) / pose.pixelsPerUnit;
        if (direction > 4)
            local.x = -local.x;
        Vector3 point = artwork.transform.TransformPoint(local);
        Vector3 forward = artwork.transform.forward;
        // Project the exact painted pixel onto the combat plane along the camera's viewing axis.
        return point + forward * ((-.34f - point.z) / forward.z);
    }

    internal void PlayAttack(FormAttack skill, int direction, Vector2 aim, float age, float timing)
    {
        attack = skill;
        attackFacing = direction;
        attackDirection = aim;
        attackStartedAt = VisualNow - age;
        attackTimeScale = timing;
        attackHeldUntil = 0d;
        SetMotion(Vector2.zero, false);
    }

    internal void HoldAttack(float seconds)
    {
        if (attack == null)
            return;
        double now = VisualNow;
        double until = Math.Max(attackHeldUntil, now + seconds);
        attackStartedAt += until - Math.Max(now, attackHeldUntil);
        attackHeldUntil = until;
    }

    internal void CancelAttack()
    {
        attack = null;
        if (!holdingClawPose)
            return;

        holdingClawPose = false;
        clawOffset = Vector3.zero;
        artwork.transform.localPosition = baseLocalPosition + elevationOffset;
        artwork.transform.localScale = restingScale;
        animator.speed = restingAnimatorSpeed;
        activeState = 0;
        wasRunning = false;
    }

    private void Awake()
    {
        movement = GetComponent<PlayerMovement>();
        networkFox = GetComponent<NetworkFox>();
        normalAnimatorSpeed = animator.speed;
        body = GetComponent<Rigidbody2D>();
        artwork = animator.GetComponent<SpriteRenderer>();
        if (artwork != null)
            baseLocalPosition = artwork.transform.localPosition;
    }

    private void OnEnable()
    {
        activeState = 0;
        wasRunning = false;
        shadow?.SetVisible(true);
    }

    private void Start()
    {
        if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
        {
            shadow = new GroundShadow(transform, artwork, form?.ShadowDiameter ?? FoxShadowDiameter);
        }
    }

    private void OnDisable()
    {
        CancelAttack();
        shadow?.SetVisible(false);
    }

    private void OnDestroy()
    {
        shadow?.Dispose();
        shadow = null;
    }

    private void Update()
    {
        if (!holdingClawPose)
            animator.speed = normalAnimatorSpeed * (Presentation != null ? Presentation.VisualSpeed : 1f);
        if (movement != null)
            SetMotion(movement.ScreenInput, body.linearVelocity.sqrMagnitude > 0.01f);
    }

    private void LateUpdate()
    {
        if (shadow == null)
            return;
        if (artwork.forceRenderingOff)
        {
            shadow.SetVisible(false);
            return;
        }
        // Generated attack frames include VFX. Project the matching idle body during attacks.
        int direction = attack != null ? attackFacing : facing;
        Sprite bodyFrame = form != null
            ? form.Frame(direction, attack == null && wasRunning, VisualNow - formStartedAt)
            : artwork.sprite;
        bool flipped = form != null ? form.FlipForDirection(direction) : artwork.flipX;
        shadow.SetFrame(bodyFrame, flipped, artwork.flipY);
        shadow.SetVisible(artwork.enabled);
    }

    public void SetMotion(Vector2 input, bool running)
    {
        if (input != Vector2.zero)
        {
            facing = ScreenDirection(input.x, input.y);
        }

        if (attack != null)
        {
            float elapsed = (float)((Math.Max(VisualNow, attackHeldUntil) - attackStartedAt) / attackTimeScale);
            if (elapsed < attack.Duration)
            {
                artwork.flipX = attackFacing > 4;
                if (attack == FormCombat.OriginalFox.melee)
                    DrawClawMotion(elapsed);
                else
                    artwork.sprite = attack.Frame(attackFacing, attack.PoseAt(elapsed));
                return;
            }
            facing = attackFacing;
            CancelAttack();
        }

        if (form != null)
        {
            artwork.flipX = form.FlipForDirection(facing);
            if (wasRunning != running)
                formStartedAt = VisualNow;
            wasRunning = running;
            artwork.sprite = form.Frame(facing, running, VisualNow - formStartedAt);
            return;
        }

        artwork.flipX = facing > (int)Facing.Up;
        int foxFacing = artwork.flipX ? FormAtlas.Directions - facing : facing;
        int nextState = (running ? RunStates : IdleStates)[foxFacing];
        if (nextState == activeState)
            return;

        float phase = running && wasRunning
            ? Mathf.Repeat(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, 1f)
            : 0f;
        animator.Play(nextState, 0, phase);
        activeState = nextState;
        wasRunning = running;
    }

    private void DrawClawMotion(float elapsed)
    {
        Transform art = artwork.transform;
        if (!holdingClawPose)
        {
            restingScale = art.localScale;
            restingAnimatorSpeed = animator.speed;
            animator.speed = 0f;
            holdingClawPose = true;
            activeState = 0;
        }

        int row = FormAttack.Row(attackFacing);
        bool windingUp = elapsed < attack.windup;
        float sinceRelease = elapsed - attack.windup;
        float release = Mathf.Clamp01(sinceRelease / attack.active);
        float recover = Mathf.Clamp01((sinceRelease - attack.active) / attack.recovery);
        float crouch = Mathf.SmoothStep(0f, 1f, elapsed / attack.windup);
        float forward = windingUp ? -.15f * crouch
            : Mathf.SmoothStep(.16f, .38f, release) * (1f - Mathf.SmoothStep(0f, 1f, recover));
        float squeeze = windingUp ? crouch : 0f;
        float stretch = windingUp ? 0f : (1f - recover) * Mathf.Lerp(.65f, 1f, release);
        clawOffset = (Vector3)attackDirection * forward;
        art.localPosition = baseLocalPosition + clawOffset + elevationOffset;
        art.localScale = Vector3.Scale(restingScale, new Vector3(1f + .13f * squeeze, 1f - .23f * squeeze + .10f * stretch, 1f));

        bool striking = !windingUp && recover < .55f;
        int state = striking ? RunStates[row] : IdleStates[row];
        if (activeState != state)
        {
            animator.Play(state, 0, striking ? .44f : 0f);
            activeState = state;
        }
    }

    // Clockwise across screen from down: down, down-right, right, up-right, up, up-left, left, down-left.
    public static int ScreenDirection(float x, float y)
    {
        int step = (int)Math.Round(Math.Atan2(x, -y) * 4d / Math.PI);
        return (step + FormAtlas.Directions) % FormAtlas.Directions;
    }

    public void SetForm(FormAtlas replacement)
    {
        CancelAttack();
        form = replacement;
        shadow?.ResetFrames();
        shadow?.SetDiameter(replacement?.ShadowDiameter ?? FoxShadowDiameter);
        RefreshArtwork();
    }

    private void RefreshArtwork()
    {
        if (animator == null)
            return;

        animator.enabled = form == null;
        activeState = 0;
        wasRunning = false;
        formStartedAt = VisualNow;
        if (animator.gameObject.activeInHierarchy)
            SetMotion(Vector2.zero, false);
    }

    private static int[] StateHashes(string action)
    {
        string[] facings = Enum.GetNames(typeof(Facing));
        return Array.ConvertAll(facings, direction => Animator.StringToHash($"Base Layer.{action}{direction}"));
    }
}
