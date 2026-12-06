using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using static FormCombatGeometry;

internal enum TrialAttackStyle : byte { BlueSlash, RedSlash, Shot, FoxClaw, DamageTick }

internal struct TrialTargetState : INetworkSerializable, IEquatable<TrialTargetState>
{
    public Vector2 Position;
    public float Health;
    public float MaxHealth;
    public bool Visible;
    public float DissolveDuration;
    public float DissolveSpread;

    public bool Broken => !Visible && MaxHealth > 0f;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref Position);
        serializer.SerializeValue(ref Health);
        serializer.SerializeValue(ref MaxHealth);
        serializer.SerializeValue(ref Visible);
        if (Broken)
        {
            serializer.SerializeValue(ref DissolveDuration);
            serializer.SerializeValue(ref DissolveSpread);
        }
        else if (serializer.IsReader)
        {
            DissolveDuration = DissolveSpread = 0f;
        }
    }

    public bool Equals(TrialTargetState other) => Position.Equals(other.Position) && Health == other.Health
        && MaxHealth == other.MaxHealth && Visible == other.Visible
        && DissolveDuration == other.DissolveDuration && DissolveSpread == other.DissolveSpread;
}

public sealed partial class TrialCombatArena : MonoBehaviour
{
    private const float ProjectileRangeMargin = 1f;
    private const ulong MovingDummy = ulong.MaxValue - 2;
    private const float PatrolPeriod = 8.4f;

    [Serializable]
    private sealed class MeleeSettings
    {
        [InspectorName("范围"), Min(0.1f)] public float reach = 2.35f;
        [InspectorName("挥砍角度"), Range(15f, 180f)] public float angle = 116f;
        [InspectorName("冷却（秒）"), Min(0.06f)] public float cooldown = 0.32f;
        [InspectorName("剑气持续（秒）"), Min(0.08f)] public float duration = 0.23f;
        [InspectorName("卡肉（秒）"), Range(0f, 0.25f)] public float hitStop = 0.075f;
        [InspectorName("击退距离"), Min(0f)] public float knockback = 0.92f;
        [InspectorName("震屏幅度"), Min(0f)] public float shake = 0.12f;
    }

    [Serializable]
    private sealed class RangedSettings
    {
        [InspectorName("冷却（秒）"), Min(0.06f)] public float cooldown = 0.21f;
        [InspectorName("弹速"), Min(0.1f)] public float speed = 16.5f;
        [InspectorName("限制射程")] public bool limitedRange;
        [InspectorName("限制射程时的距离"), Min(0.1f)] public float distance = 12f;
        [InspectorName("碰撞半径"), Min(0.04f)] public float radius = 0.14f;
        [InspectorName("穿透靶子")] public bool pierce = true;
        [InspectorName("击退距离"), Min(0f)] public float knockback = 0.46f;
        [InspectorName("震屏幅度"), Min(0f)] public float shake = 0.065f;
    }

    [Serializable]
    private sealed class TargetSettings
    {
        [InspectorName("生命值"), Min(1f)] public float health = 100f;
        [InspectorName("碰撞半径"), Min(0.12f)] public float radius = 0.62f;
        [InspectorName("重生等待（秒）"), Min(0f)] public float respawnDelay = 0.85f;
        [InspectorName("粒子消散（秒）"), Range(0.15f, 2f)] public float dissolveDuration = 0.55f;
        [InspectorName("粒子扩散"), Range(0.1f, 2f)] public float dissolveSpread = 0.95f;
        [InspectorName("闪白持续（秒）"), Min(0f)] public float flash = 0.105f;
        [InspectorName("击退持续（秒）"), Min(0.02f)] public float knockbackDuration = 0.18f;
        [InspectorName("震屏持续（秒）"), Min(0f)] public float shakeDuration = 0.16f;
    }

    [SerializeField, InspectorName("近战")] private MeleeSettings melee = new();
    [SerializeField, InspectorName("远程")] private RangedSettings ranged = new();
    [SerializeField, InspectorName("白盒靶与反馈")] private TargetSettings target = new();
    [SerializeField] private SpriteRenderer dummy;
    [SerializeField] private SpriteRenderer movingDummy;
    [SerializeField, InspectorName("启用训练目标")] private bool enablePracticeTargets = true;
    [SerializeField] private Sprite solidSprite;
    [SerializeField] private SpriteRenderer formGround;

    private struct Shot
    {
        public uint Id;
        public ulong Shooter;
        public Vector2 Position;
        public Vector2 Direction;
        public float Remaining;
        public float Speed;
        public float Radius;
        public float Damage;
        public float Knockback;
        public float Shake;
        public bool Pierce;
        public byte HitTargets;
    }

    private sealed class PracticeTarget
    {
        public readonly SpriteRenderer Renderer;
        public readonly Vector2 Home;
        public readonly ulong Id;
        public readonly Material DefaultMaterial;
        public readonly Transform ShadowAnchor;
        public readonly GroundShadow Shadow;
        public TrialTargetState State, Shown;
        public Vector2 RetreatStart, RetreatEnd, DisplayPosition, DisplayVelocity;
        public double RetreatAt, RetreatUntil, RespawnAt, FlashUntil;
        public float PatrolTime;
        public SpriteRenderer HealthBack, HealthFill;
        public SpriteDeathEffect DeathEffect;

        public bool Moving => Id == MovingDummy;

        public PracticeTarget(SpriteRenderer renderer, ulong id, Transform parent)
        {
            Renderer = renderer;
            Id = id;
            Home = renderer.transform.position;
            DefaultMaterial = renderer.sharedMaterial;
            renderer.enabled = false;
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                return;

            ShadowAnchor = new GameObject("训练目标地面落点").transform;
            ShadowAnchor.SetParent(parent, false);
            ShadowAnchor.position = Home;
            Shadow = new GroundShadow(ShadowAnchor, renderer, .85f);
            UpdateTargetShadowShape(this);
            Shadow.SetVisible(false);
        }
    }

    internal static TrialCombatArena Active { get; private set; }
    internal static TrialCombatArena FormArena { get; private set; }
    internal bool IsFormArena => formGround != null;
    private Bounds Area => IsFormArena
        ? new Bounds(CapitalLayout.SurvivalTrial.center, CapitalLayout.SurvivalTrial.size)
        : WhiteboxTrialZone.Active.GroundBounds;
    internal Vector3 MarkerPosition => new(Area.center.x, Area.min.y + 1.1f, 0f);
    private readonly List<Shot> shots = new();
    private readonly List<PracticeTarget> targets = new(2);
    private readonly RaycastHit2D[] formCastHits = new RaycastHit2D[24];
    private readonly Collider2D[] formOverlapHits = new Collider2D[16];
    private static readonly ContactFilter2D SolidFilter = new() { useTriggers = false };
    private NetworkFox host;
    private uint nextShot;
    private Material flashMaterial;
    private TrialCombatEffects effects;
    internal FormCombatWorld CombatWorld { get; private set; }
    private FormEffectsView formEffects;

    private void Awake()
    {
        if (IsFormArena) BuildSurvivalTrial();
        if (!enablePracticeTargets && !IsFormArena)
        {
            if (dummy != null) dummy.enabled = false;
            if (movingDummy != null) movingDummy.enabled = false;
            return;
        }
        if (dummy != null)
            targets.Add(new PracticeTarget(dummy, FormCombatWorld.Dummy, transform));
        if (movingDummy != null && IsFormArena)
            targets.Add(new PracticeTarget(movingDummy, MovingDummy, transform));
    }

    private PracticeTarget TargetForActor(ulong id)
    {
        foreach (PracticeTarget item in targets)
            if (item.Id == id) return item;
        return null;
    }

    private void OnEnable()
    {
        if (IsFormArena)
            FormArena = this;
        else
            Active = this;
    }

    private void OnDisable()
    {
        if (Active == this)
            Active = null;
        if (FormArena == this)
            FormArena = null;
        ClearRoom();
    }

    private void OnDestroy()
    {
        foreach (PracticeTarget item in targets)
            item.Shadow?.Dispose();
        if (flashMaterial != null)
            Destroy(flashMaterial);
        if (survivalMesh != null) Destroy(survivalMesh);
        if (survivalMaterial != null) Destroy(survivalMaterial);
    }

    internal void AttachHost(NetworkFox player)
    {
        host = player;
        formEffects ??= new FormEffectsView(transform, FindFormVisualActor);
        CombatWorld ??= new FormCombatWorld((byte)(IsFormArena ? 0 : 1), () => host != null ? host.ArenaTime : 0d,
            LiveFormActors, ApplyFormDamage, FormTravel, static (_, _) => true, evt => host?.FormVisualRpc(evt),
            CanStandForForm, MoveFormActor, moveTravel: MoveTravelForForm,
            areaBounds: () =>
            {
                Bounds bounds = Area;
                return Rect.MinMaxRect(bounds.min.x, bounds.min.y, bounds.max.x, bounds.max.y);
            },
            backlashPenalty: static (owner, ranged, extra) => owner?.AddBacklashCooldown(ranged, extra));
        CombatWorld.Reset();
        shots.Clear();
        nextShot = 0;
        foreach (PracticeTarget item in targets)
        {
            if (!IsFormArena) ResetTarget(item);
            else
            {
                item.State = default;
                item.RespawnAt = 0;
                PublishTarget(item);
            }
        }
    }

    internal void ClearRoom()
    {
        host = null;
        survivalRunning = false;
        CombatWorld?.Reset();
        formEffects?.Dispose();
        formEffects = null;
        shots.Clear();
        effects?.Dispose();
        effects = null;
        foreach (PracticeTarget item in targets)
        {
            item.Shown = default;
            item.Shadow?.SetVisible(false);
            item.FlashUntil = 0d;
            if (item.DeathEffect != null)
                Destroy(item.DeathEffect.gameObject);
            item.DeathEffect = null;
            item.Renderer.enabled = false;
            item.Renderer.sharedMaterial = item.DefaultMaterial;
            if (item.HealthBack != null)
                item.HealthBack.enabled = item.HealthFill.enabled = false;
        }
    }

    internal void Attack(NetworkFox attacker, bool isRanged, Vector2 direction)
    {
        if (host == null || targets.Count == 0 || WhiteboxTrialZone.Active == null || !attacker.IsInTrialZone)
            return;

        var balance = FormCombatBalance.Rules;
        float cycle = balance.BalancedCycle(isRanged ? ranged.cooldown : melee.cooldown, isRanged);
        if (!isRanged)
            cycle = Mathf.Max(cycle, melee.duration + melee.hitStop);
        if (!attacker.ConsumeAttackCycle(Time.unscaledTimeAsDouble, cycle, isRanged))
            return;

        float damage = balance.FoxDps * cycle;
        Bounds area = WhiteboxTrialZone.Active.GroundBounds;
        Vector2 origin = attacker.TrialPosition;
        if (isRanged)
        {
            float distance = ProjectileTravelDistance(area, origin, direction, ranged.limitedRange, ranged.distance);
            if (distance <= 0.001f)
                return;
            var shot = new Shot { Id = ++nextShot, Shooter = attacker.OwnerClientId, Position = origin, Direction = direction,
                Remaining = distance, Speed = balance.BalancedSpeed(ranged.speed), Radius = ranged.radius, Damage = damage,
                Knockback = ranged.knockback, Shake = ranged.shake, Pierce = ranged.pierce };
            shots.Add(shot);
            host.TrialShotRpc(shot.Id, origin, direction, shot.Speed, distance, shot.Radius);
            return;
        }

        PracticeTarget item = targets[0];
        bool hit = item.State.Health > 0f && HitsSector(item.State.Position - origin, direction, melee.reach, melee.angle, target.radius);
        float pause = hit ? melee.hitStop : 0f;
        TrialAttackStyle style = attacker.NextTrialSlash();
        attacker.TrialSlashRpc(direction, melee.reach, melee.angle, melee.duration, pause, style);
        if (!hit)
            return;

        Vector2 push = item.State.Position - origin;
        if (push.sqrMagnitude < 0.001f)
            push = direction;
        Strike(item, attacker.OwnerClientId, item.State.Position, push.normalized, damage, melee.knockback,
            pause, melee.shake, style, 0, false);
    }

    private void FixedUpdate()
    {
        if (host == null || !host.IsSpawned || (!IsFormArena && WhiteboxTrialZone.Active == null))
            return;

        double now = Time.unscaledTimeAsDouble;
        if (IsFormArena)
        {
            if (!AdvanceSurvivalTrial(now)) return;
        }
        else
            foreach (PracticeTarget item in targets)
                AdvanceTarget(item, now);
        CombatWorld?.Tick(Time.fixedDeltaTime);
        for (int index = 0; index < shots.Count;)
        {
            Shot shot = shots[index];
            float step = Mathf.Min(shot.Remaining, shot.Speed * Time.fixedDeltaTime);
            if (HitShotTargets(ref shot, step))
            {
                shots.RemoveAt(index);
                continue;
            }

            shot.Position += shot.Direction * step;
            shot.Remaining -= step;
            if (shot.Remaining <= 0.001f)
                shots.RemoveAt(index);
            else
                shots[index++] = shot;
        }
    }

    private bool HitShotTargets(ref Shot shot, float step)
    {
        while (true)
        {
            int nearest = -1;
            float firstContact = float.PositiveInfinity;
            for (int i = 0; i < targets.Count; i++)
            {
                PracticeTarget item = targets[i];
                if ((shot.HitTargets & (1 << i)) != 0 || item.State.Health <= 0f
                    || !TryBulletContact(item.State.Position - shot.Position, shot.Direction, step,
                        target.radius + shot.Radius, out float contact) || contact >= firstContact)
                    continue;
                nearest = i;
                firstContact = contact;
            }

            if (nearest < 0) return false;
            shot.HitTargets |= (byte)(1 << nearest);
            Strike(targets[nearest], shot.Shooter, shot.Position + shot.Direction * firstContact, shot.Direction,
                shot.Damage, shot.Knockback, 0f, shot.Shake, TrialAttackStyle.Shot, shot.Id, !shot.Pierce);
            if (!shot.Pierce) return true;
        }
    }

    private List<FormCombatWorld.Actor> LiveFormActors()
    {
        var list = new List<FormCombatWorld.Actor>();
        foreach (PracticeTarget item in targets)
            if (item.State.Visible && item.State.Health > 0f)
                list.Add(new FormCombatWorld.Actor(item.Id, 0, item.State.Position, target.radius,
                    health: item.State.Health, maxHealth: item.State.MaxHealth));
        foreach (var networkObject in host.NetworkManager.SpawnManager.SpawnedObjects.Values)
            if (networkObject.TryGetComponent(out NetworkFox player) && player.CombatArena == this && !player.InMatchArena)
            {
                float maxHp = player.EquippedCombat?.MaxHealth ?? MatchArena.FullHealth;
                list.Add(new FormCombatWorld.Actor(player.OwnerClientId, 1, player.TrialPosition, .35f,
                    player: player, health: player.IsInSurvivalTrial ? player.SurvivalHealth : maxHp, maxHealth: maxHp));
            }
        return list;
    }

    internal float ClipBlinkAgainstTargets(Vector2 origin, Vector2 heading, float limit, float moverRadius)
    {
        foreach (PracticeTarget item in targets)
        {
            TrialTargetState state = item.Shown.Health > 0f ? item.Shown : item.State;
            if (!state.Visible || state.Health <= 0f) continue;
            Vector2 offset = state.Position - origin;
            if (Vector2.Dot(offset, heading) <= 0f) continue;
            if (FormCombatGeometry.TryBulletContact(offset, heading, limit, moverRadius + target.radius, out float hit))
                limit = Mathf.Min(limit, Mathf.Max(0f, hit - .015f));
        }
        return limit;
    }

    private static bool IsStaticObstacle(Collider2D collider)
        => collider != null && !collider.isTrigger && collider.GetComponentInParent<NetworkFox>() == null;

    private float FormTravel(Vector2 point, Vector2 direction, float limit, float radius)
        => IsFormArena ? Mathf.Max(0f, limit) : Mathf.Min(limit, ProjectileTravelDistance(Area, point, direction, false, 0f));

    private bool CanStandForForm(Vector2 point, float radius)
    {
        if (IsFormArena)
        {
            Rect play = CapitalLayout.SurvivalTrial;
            if (point.x < play.xMin + radius || point.x > play.xMax - radius
                || point.y < play.yMin + radius || point.y > play.yMax - radius) return false;
            int hits = Physics2D.OverlapCircle(point, Mathf.Max(.05f, radius - .02f), SolidFilter, formOverlapHits);
            for (int i = 0; i < hits; i++)
                if (IsStaticObstacle(formOverlapHits[i])) return false;
            return true;
        }
        Bounds area = Area;
        return point.x >= area.min.x + radius && point.x <= area.max.x - radius &&
            point.y >= area.min.y + radius && point.y <= area.max.y - radius;
    }

    private float MoveTravelForForm(Vector2 point, Vector2 direction, float limit, float radius)
    {
        if (IsFormArena)
        {
            if (limit <= 0f) return 0f;
            int hits = Physics2D.CircleCast(point, Mathf.Max(.05f, radius - .02f), direction, SolidFilter, formCastHits, limit + .025f);
            for (int i = 0; i < hits; i++)
            {
                RaycastHit2D hit = formCastHits[i];
                if (IsStaticObstacle(hit.collider) && Vector2.Dot(hit.normal, direction) < -.01f)
                    limit = Mathf.Min(limit, Mathf.Max(0f, hit.distance - .025f));
            }
            return Mathf.Max(0f, limit);
        }
        Bounds area = Area;
        Vector2 min = (Vector2)area.min + Vector2.one * radius, max = (Vector2)area.max - Vector2.one * radius;
        if (Mathf.Abs(direction.x) > .00001f)
            limit = Mathf.Min(limit, ((direction.x > 0f ? max.x : min.x) - point.x) / direction.x);
        if (Mathf.Abs(direction.y) > .00001f)
            limit = Mathf.Min(limit, ((direction.y > 0f ? max.y : min.y) - point.y) / direction.y);
        return Mathf.Max(0f, limit);
    }

    private void MoveFormActor(FormCombatWorld.Actor actor, Vector2 point)
    {
        if (actor.Player != null)
        {
            actor.Player.MoveByWorkshop(point);
            return;
        }
        if (TargetForActor(actor.Id) is not { } targetItem) return;
        targetItem.State.Position = point;
        targetItem.RetreatUntil = 0;
        PublishTarget(targetItem);
    }

    private (Transform Follow, NetworkFox Player) FindFormVisualActor(ulong id)
    {
        if (TargetForActor(id) is { } item)
            return (item.Renderer.transform, null);
        var manager = Unity.Netcode.NetworkManager.Singleton;
        if (manager != null && id != FormCombatWorld.NoActor)
            foreach (var networkObject in manager.SpawnManager.SpawnedObjects.Values)
                if (networkObject.TryGetComponent(out NetworkFox player) && player.OwnerClientId == id)
                    return (player.transform, player);
        return (null, null);
    }

    internal bool HasLocalBomb(NetworkFox local)
    {
        if (local == null) return false;
        if (host != null && host.IsServer) return CombatWorld != null && CombatWorld.HasBomb(local.CombatId);
        double now = NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : local.ArenaTime;
        return formEffects != null && formEffects.HasActiveBomb(local.CombatId, now);
    }

    internal bool CanLocalPassBomb(NetworkFox local)
    {
        if (local == null) return false;
        if (host != null && host.IsServer) return CombatWorld != null && CombatWorld.CanPassBomb(local.CombatId);
        double now = NetworkManager.Singleton != null ? NetworkManager.Singleton.ServerTime.Time : local.ArenaTime;
        if (formEffects == null || !formEffects.TryGetActiveBomb(local.CombatId, now, out float radius)) return false;
        Vector2 origin = local.TrialPosition;
        float targetReach = radius + target.radius;
        float targetReachSq = targetReach * targetReach;
        foreach (PracticeTarget item in targets)
        {
            if (!item.State.Visible || item.State.Health <= 0f) continue;
            if (formEffects.HasActiveBomb(item.Id, now)) continue;
            if ((item.State.Position - origin).sqrMagnitude <= targetReachSq)
                return true;
        }
        NetworkManager manager = NetworkManager.Singleton;
        if (manager != null)
        {
            float playerReach = radius + .35f;
            float playerReachSq = playerReach * playerReach;
            foreach (var obj in manager.SpawnManager.SpawnedObjects.Values)
            {
                if (!obj.TryGetComponent(out NetworkFox other) || other == local || other.CombatArena != this || other.InMatchArena)
                    continue;
                if (formEffects.HasActiveBomb(other.CombatId, now)) continue;
                if ((other.TrialPosition - origin).sqrMagnitude <= playerReachSq)
                    return true;
            }
        }
        return false;
    }

    internal void ShowFormVisual(FormVfxEvent evt, double serverTime)
    {
        formEffects ??= new FormEffectsView(transform, FindFormVisualActor);
        if (evt.Channel == 3)
            effects?.StopShot(evt.Id);
        if (evt.Channel == 2)
        {
            var owner = FindFormVisualActor(evt.Owner).Player;
            FormAttack skill = owner?.CurrentFormId == evt.Form.ToString() ? owner.EquippedCombat?.VisualAttack(true) : null;
            formEffects.Show(evt, serverTime, evt.Speed, skill?.enabled != true, skill?.ProjectileTint);
        }
        else
            formEffects.Show(evt, serverTime);
    }

    private bool ApplyFormDamage(NetworkFox owner, FormCombatWorld.Actor actor, Vector2 point, Vector2 direction,
        float damage, float push, bool direct, uint shot, bool damageTick)
    {
        PracticeTarget item = TargetForActor(actor.Id);
        if (item == null || item.State.Health <= 0f)
            return false;
        if (damage > 0f || push > 0f)
            Strike(item, owner != null ? owner.OwnerClientId : FormCombatWorld.NoActor, point, direction, damage, push, 0f,
                .065f, damageTick ? TrialAttackStyle.DamageTick : shot != 0 || !direct ? TrialAttackStyle.Shot : TrialAttackStyle.BlueSlash,
                shot, false);
        return item.State.Health > 0f;
    }

    internal void FireFormShot(NetworkFox attacker, Vector2 origin, Vector2 direction, FormAttack skill, byte facing)
    {
        float distance = IsFormArena
            ? (skill.limitedRange ? skill.distance : ((Vector2)Area.size).magnitude + ProjectileRangeMargin)
            : ProjectileTravelDistance(Area, origin, direction, skill.limitedRange, skill.distance);
        if (host == null || distance <= .001f)
            return;
        var shot = new Shot { Id = ++nextShot, Shooter = attacker.OwnerClientId, Position = origin, Direction = direction,
            Remaining = distance, Speed = skill.speed, Radius = skill.radius, Damage = skill.damage,
            Knockback = skill.knockback, Shake = ranged.shake, Pierce = skill.pierce };
        shots.Add(shot);
        attacker.FormEffectRpc(new Unity.Collections.FixedString128Bytes(attacker.CurrentFormId), true, facing,
            shot.Id, origin, direction, distance / skill.speed, IsFormArena);
    }

    internal bool StrikeFormMelee(NetworkFox attacker, Vector2 origin, Vector2 direction, FormAttack skill, float reach)
    {
        if (host == null) return false;

        bool foxClaw = skill == FormCombat.OriginalFox.melee;
        float pause = foxClaw ? 0.05f : Mathf.Min(melee.hitStop, skill.recovery);
        bool hit = false;
        foreach (PracticeTarget item in targets)
        {
            if (item.State.Health <= 0f || !HitsFormMelee(item.State.Position - origin, direction, skill, reach, target.radius))
                continue;
            Strike(item, attacker.OwnerClientId, item.State.Position, direction, skill.damage, skill.knockback,
                pause, foxClaw ? 0.065f : melee.shake, foxClaw ? TrialAttackStyle.FoxClaw : TrialAttackStyle.BlueSlash, 0, false);
            hit = true;
        }
        return hit;
    }

    private void Strike(PracticeTarget item, ulong shooter, Vector2 point, Vector2 direction, float damage,
        float knockback, float pause, float shake, TrialAttackStyle style, uint shotId, bool stopShot)
    {
        double now = Time.unscaledTimeAsDouble;
        float applied = Mathf.Min(item.State.Health, damage);
        bool impact = applied > 0f && style != TrialAttackStyle.DamageTick;
        if (impact)
        {
            pause = Mathf.Max(pause, MatchArena.DirectHitStop);
            var attacker = host.NetworkManager.SpawnManager.GetPlayerNetworkObject(shooter);
            if (attacker != null && attacker.TryGetComponent(out NetworkFox fox))
                fox.StopForTrialHit(pause);
        }
        item.State.Health -= applied;
        Vector2 destination = ClampToArena(item.State.Position + direction * knockback);
        bool lethal = item.State.Health <= 0f;
        if (lethal)
        {
            item.RetreatAt = item.RetreatUntil = 0d;
            item.State.Position = destination;
            item.State.Visible = false;
            item.State.DissolveDuration = target.dissolveDuration;
            item.State.DissolveSpread = target.dissolveSpread;
            item.RespawnAt = now + Mathf.Max(target.respawnDelay, target.dissolveDuration);
        }
        else if (knockback > 0f)
        {
            item.RetreatStart = item.State.Position;
            item.RetreatEnd = destination;
            item.RetreatAt = now + pause;
            item.RetreatUntil = item.RetreatAt + target.knockbackDuration;
        }
        PublishTarget(item);
        host.TrialHitRpc(shooter, point, direction, style, shotId, stopShot, applied, impact ? pause : 0f,
            impact && !lethal ? target.flash : 0f, TrialCombatEffects.HitShake(style, applied, shake), target.shakeDuration,
            IsFormArena, item.Moving);
    }

    private void AdvanceTarget(PracticeTarget item, double now)
    {
        if (item.State.Broken)
        {
            if (now >= item.RespawnAt) ResetTarget(item);
            return;
        }

        if (item.RetreatUntil > 0d)
        {
            if (now < item.RetreatAt) return;

            float t = Mathf.Clamp01((float)((now - item.RetreatAt) / (item.RetreatUntil - item.RetreatAt)));
            item.State.Position = Vector2.Lerp(item.RetreatStart, item.RetreatEnd, 1f - (1f - t) * (1f - t));
            if (t >= 1f)
                item.RetreatUntil = 0d;
        }
        else if (item.Moving)
        {
            item.PatrolTime = Mathf.Repeat(item.PatrolTime + Time.fixedDeltaTime, PatrolPeriod);
            float angle = item.PatrolTime * (2f * Mathf.PI / PatrolPeriod);
            Vector2 goal = item.Home + new Vector2(Mathf.Sin(angle) * 3.55f, Mathf.Sin(2f * angle) * 1.35f);
            item.State.Position = Vector2.MoveTowards(item.State.Position, ClampToArena(goal), 4.2f * Time.fixedDeltaTime);
        }
        PublishTarget(item);
    }

    private void ResetTarget(PracticeTarget item)
    {
        CombatWorld?.Forget(item.Id);
        item.RetreatAt = item.RetreatUntil = item.RespawnAt = 0d;
        item.PatrolTime = 0f;
        item.State = new TrialTargetState { Position = ClampToArena(item.Home), Health = target.health,
            MaxHealth = target.health, Visible = true };
        PublishTarget(item);
    }

    private void PublishTarget(PracticeTarget item)
        => host.PublishTrialTarget(item.State, IsFormArena, item.Moving);

    private Vector2 ClampToArena(Vector2 point)
    {
        Bounds area = Area;
        float margin = Mathf.Min(target.radius, Mathf.Min(area.extents.x, area.extents.y));
        point = new Vector2(Mathf.Clamp(point.x, area.min.x + margin, area.max.x - margin),
            Mathf.Clamp(point.y, area.min.y + margin, area.max.y - margin));
        return point;
    }

    internal static float ProjectileTravelDistance(Bounds bounds, Vector2 origin, Vector2 direction, bool limitedRange, float range)
    {
        if (!limitedRange)
            return ((Vector2)bounds.size).magnitude + ProjectileRangeMargin;

        if (Mathf.Abs(direction.x) > 0.0001f)
            range = Mathf.Min(range, ((direction.x > 0f ? bounds.max.x : bounds.min.x) - origin.x) / direction.x);
        if (Mathf.Abs(direction.y) > 0.0001f)
            range = Mathf.Min(range, ((direction.y > 0f ? bounds.max.y : bounds.min.y) - origin.y) / direction.y);
        return Mathf.Max(0f, range);
    }

    internal void ShowTarget(TrialTargetState state, bool initial, bool moving = false)
    {
        PracticeTarget item = TargetForActor(moving ? MovingDummy : FormCombatWorld.Dummy);
        if (item == null) return;

        bool visibilityChanged = item.Shown.Visible != state.Visible;
        bool healthChanged = item.Shown.Health != state.Health || item.Shown.MaxHealth != state.MaxHealth;
        if (!initial && item.Shown.Visible && state.Broken)
        {
            Vector2 knockback = state.Position - (Vector2)item.Renderer.transform.position;
            item.DeathEffect = SpriteDeathEffect.Play(item.Renderer, state.DissolveDuration, state.DissolveSpread, transform, knockback);
        }

        item.Shown = state;
        if (initial || visibilityChanged)
        {
            item.DisplayPosition = state.Position;
            item.DisplayVelocity = Vector2.zero;
            if (state.Visible)
            {
                item.Renderer.transform.position = state.Position;
                item.FlashUntil = 0d;
            }
            item.Renderer.enabled = state.Visible;
            if (item.ShadowAnchor != null) item.ShadowAnchor.position = state.Position;
            item.Shadow?.SetVisible(state.Visible);
        }
        if (initial || visibilityChanged || healthChanged)
            UpdateHealthBar(item);
    }

    internal void ShowSlash(FoxAnimator attacker, Vector2 direction, float reach, float degrees, float duration, float pause, TrialAttackStyle style)
        => VisualEffects()?.Slash(attacker, direction, reach, degrees, duration, pause, style);

    internal void ShowFoxClaw(FoxAnimator attacker, Vector2 direction, float reach, float degrees)
        => VisualEffects()?.FoxClaw(attacker, direction, reach, degrees);

    internal void ShowShot(uint id, Vector2 origin, Vector2 direction, float speed, float distance, float radius)
        => VisualEffects()?.Shot(id, origin, direction, speed, distance, radius);

    internal void ShowFormEffect(FormAttack skill, bool rangedAttack, byte facing, uint shotId, Vector2 origin,
        Vector2 direction, float duration, FoxAnimator attacker)
        => VisualEffects()?.FormEffect(skill, rangedAttack, facing, shotId, origin, direction, duration, attacker);

    internal void ShowHit(Vector2 point, Vector2 direction, TrialAttackStyle style, uint shotId, bool stopShot,
        float damage, float flash, ulong shooter, float pause, bool moving)
    {
        if (TargetForActor(moving ? MovingDummy : FormCombatWorld.Dummy) is { } item)
        {
            if (flash > 0f)
                item.FlashUntil = Time.unscaledTimeAsDouble + flash;
            MatchArena.Active?.ShowTrialDamage(item.Renderer.transform.position, damage);
        }
        var view = VisualEffects();
        view?.Hit(point, direction, style, shotId, stopShot, damage);
        if (pause > 0f && FindFormVisualActor(shooter).Player is NetworkFox attacker)
        {
            attacker.HoldArenaAttack(pause);
            view?.HoldMelee(attacker.transform, pause);
        }
    }

    private TrialCombatEffects VisualEffects()
    {
        if (effects == null && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
            effects = new TrialCombatEffects(transform);
        return effects;
    }

    private void LateUpdate()
    {
        var manager = Unity.Netcode.NetworkManager.Singleton;
        if (formEffects != null && manager != null && manager.IsListening)
            formEffects.Tick(manager.ServerTime.Time);
        effects?.Tick();
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            return;

        foreach (PracticeTarget item in targets)
            if (item.Shown.Visible) UpdateTargetView(item);
    }

    private void UpdateTargetView(PracticeTarget item)
    {
        item.DisplayPosition = Vector2.SmoothDamp(item.DisplayPosition, item.Shown.Position, ref item.DisplayVelocity,
            0.036f, Mathf.Infinity, Time.unscaledDeltaTime);
        item.Renderer.transform.position = item.DisplayPosition;
        if (item.ShadowAnchor != null) item.ShadowAnchor.position = item.DisplayPosition;
        UpdateTargetShadowShape(item);
        item.Shadow?.SetVisible(item.Renderer.enabled);
        bool flashing = Time.unscaledTimeAsDouble < item.FlashUntil;
        if (flashing && flashMaterial == null)
        {
            Shader shader = Resources.Load<Shader>("TrialHitFlash");
            if (shader != null)
                flashMaterial = new Material(shader);
        }
        Material appearance = flashing && flashMaterial != null ? flashMaterial : item.DefaultMaterial;
        if (item.Renderer.sharedMaterial != appearance)
            item.Renderer.sharedMaterial = appearance;
    }

    private static void UpdateTargetShadowShape(PracticeTarget item)
    {
        SpriteRenderer renderer = item.Renderer;
        if (item.Shadow == null || renderer.sprite == null)
            return;
        // PeerBlock paints a unit cube: its screen width is sqrt(2) times its floor side.
        float side = renderer.sprite.rect.width / renderer.sprite.pixelsPerUnit
            * Mathf.Abs(renderer.transform.lossyScale.x) / Mathf.Sqrt(2f);
        item.Shadow.SetPrism(new Rect(Vector2.one * (-side * .5f), Vector2.one * side), side);
    }

    private void UpdateHealthBar(PracticeTarget item)
    {
        if (!item.Shown.Visible || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
        {
            if (item.HealthBack != null)
                item.HealthBack.enabled = item.HealthFill.enabled = false;
            return;
        }
        if (item.HealthBack == null)
        {
            Transform parent = item.Renderer.transform;
            item.HealthBack = BuildBar(parent, "靶子血量底", new Color32(44, 48, 54, 235), 7);
            item.HealthFill = BuildBar(parent, "靶子血量", new Color32(231, 125, 108, 255), 8);
        }
        float fill = item.Shown.MaxHealth > 0f ? Mathf.Clamp01(item.Shown.Health / item.Shown.MaxHealth) : 0f;
        item.HealthBack.enabled = true;
        item.HealthFill.enabled = fill > 0f;
        item.HealthFill.transform.localScale = new Vector3(0.90f * fill, 0.08f, 1f);
        item.HealthFill.transform.localPosition = new Vector3(-0.45f + 0.45f * fill, 1.25f, 0f);
    }

    private SpriteRenderer BuildBar(Transform parent, string name, Color32 tint, int order)
    {
        var bar = new GameObject(name, typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        bar.sprite = solidSprite;
        bar.color = tint;
        bar.sortingOrder = order;
        bar.transform.SetParent(parent, false);
        bar.transform.localPosition = new Vector3(0f, 1.25f, 0f);
        bar.transform.localScale = new Vector3(0.96f, 0.13f, 1f);
        return bar;
    }
}
