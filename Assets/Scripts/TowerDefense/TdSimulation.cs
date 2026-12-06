using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

internal enum TdAiDifficulty : byte { Easy, Normal, Hard }

internal enum TdUltState : byte
{
    Charging,
    Ready,
    Active
}

// The host supplies decks in slot order, then sends commands and advances one shared clock.
// Actor enumeration is in stable spawn/slot order. No random draws or Unity scene queries.
internal sealed class TdSimulation : IDisposable
{
    internal const float MaxElixir = 10f, StartingElixir = 5f, TickSeconds = .05f;
    internal const double BattleDurationSeconds = 600d;
    private readonly TdAiDifficulty aiDifficulty;
    private readonly double aiDeployInterval, aiUltimateDelay;
    private readonly float aiElixirRate;
    private readonly double battleDuration;
    internal const int DoubleElixirAt = 120;
    private const float ElixirPerSecond = .65f;
    internal sealed class Player
    {
        internal int Slot { get; }
        internal byte Team { get; }
        internal bool Alive => BaseHealth > 0;
        internal float BaseHealth { get; set; }
        internal float Elixir { get; set; } = StartingElixir;
        internal bool AutoTriggerUlt { get; set; }
        internal IReadOnlyList<FormCombat> Deck { get; }
        internal IReadOnlyList<int> Hand { get; }
        internal IReadOnlyList<float> HandCooldown { get; }
        private readonly int[] hand;
        private readonly float[] cooldown;
        private readonly Queue<int> queue = new();
        internal float TowerCooldown;
        internal double NextAiDeploy;
        internal int AiHand;
        internal Player(int slot, byte team, float hp, IReadOnlyList<FormCombat> cards)
        {
            Slot = slot;
            Team = team;
            BaseHealth = hp;
            var deck = cards == null ? new List<FormCombat>() : new List<FormCombat>(cards);
            if (deck.Count == 0) deck.AddRange(TdCardData.CreateStarterDeck());
            foreach (var form in deck)
            {
                if (form?.IsTdCard != true || !FormMechanic.Within(form.health, .001f, float.MaxValue) ||
                    !FormMechanic.Within(form.move, 0, float.MaxValue))
                    throw new ArgumentException("无效的塔防卡组。");
                form.tdCard.Validate();
                form.tdCard.basicAttack.ResolveAttack();
                if (form.tdCard.ultimate.ultimateType == "instant") form.tdCard.ultimate.instantAttack.ResolveAttack();
            }
            Deck = deck.AsReadOnly();
            hand = new int[Math.Min(4, deck.Count)];
            cooldown = new float[hand.Length];
            for (int i = 0; i < deck.Count; i++)
                if (i < hand.Length)
                    hand[i] = i;
                else
                    queue.Enqueue(i);
            Hand = Array.AsReadOnly(hand);
            HandCooldown = Array.AsReadOnly(cooldown);
        }
        internal void Play(int index)
        {
            Elixir -= Deck[hand[index]].tdCard.cost;
            if (queue.Count == 0)
                cooldown[index] = 1.5f;
            else
            {
                queue.Enqueue(hand[index]);
                hand[index] = queue.Dequeue();
            }
        }
        internal void Recover(float dt, float rate)
        {
            Elixir = Math.Min(MaxElixir, Elixir + dt * rate);
            for (int i = 0; i < cooldown.Length; i++)
                cooldown[i] = Math.Max(0, cooldown[i] - dt);
            TowerCooldown -= dt;
        }
    }

    internal sealed class Unit
    {
        internal readonly uint Id;
        internal readonly int Slot;
        internal readonly byte Team;
        internal readonly FormCombat Form;
        internal readonly int DeckIndex;
        internal ulong ActorId => FormCombatWorld.TdUnitActorId(Id);
        internal TdCardData Card => Form.tdCard;
        internal float MaxSp => Card.ultimate.spCost;
        internal Vector2 Position { get; set; }
        internal Vector2 Facing { get; set; }
        internal float Health { get; set; }
        internal float DeployRemaining { get; set; }
        internal float Sp { get; set; }
        internal float UltRemaining { get; set; }
        internal TdUltState UltState { get; set; }
        internal double ReadySeconds;
        internal ulong Target { get; set; } = FormCombatWorld.NoActor;
        internal bool Attacking { get; set; }
        internal float Cooldown;
        internal readonly FixedString128Bytes FormId;
        internal Unit(uint id, Player player, int index, Vector2 position, Vector2 facing, FixedString128Bytes formId)
        {
            Id = id;
            Slot = player.Slot;
            Team = player.Team;
            Form = player.Deck[index];
            DeckIndex = index;
            Position = position;
            Facing = facing;
            FormId = formId;
            Health = Form.health;
            DeployRemaining = Card.deploySeconds;
            Sp = Card.ultimate.spInitial;
            if (Card.ultimate.ultimateType == "duration")
                EnhancedAttack =
                    Card.basicAttack.ResolveAttack().TdCastVariant(Card.ultimate.rangeBonus, Card.ultimate.durationEffects);
        }
        internal readonly FormAttack EnhancedAttack;
        internal FormCombatWorld.Caster Caster(float power = 1, bool ultimate = false) => new(ActorId, Team, power, FormId, tdUltimate: ultimate);
    }

    private sealed class Volley
    {
        internal Unit Unit;
        internal FormAttack Skill;
        internal FormCombatWorld.Caster Caster;
        internal FormCombatWorld.Cast Cast = new();
        internal Vector2 Aim;
        internal double Next;
        internal int Index, Count;
        internal bool Ranged, Extra;
        internal Dictionary<int, HashSet<ulong>> MeleeHits;
        internal float Interval, Reach;
        internal ulong Target;
    }

    internal ITdBoardMap Map { get; }
    internal IReadOnlyList<Player> Players { get; }
    internal IReadOnlyList<Unit> Units { get; }
    internal double Time { get; private set; }
    internal TdMatchPhase Phase { get; private set; } = TdMatchPhase.Battle;
    internal byte WinnerTeam { get; private set; }
    internal const float DefaultBaseHealth = 2400f;
    internal float BaseMaxHealth { get; }
    internal event Action<FormVfxEvent> Vfx;
    internal event Action<uint, ulong> UnitKilled;
    internal event Action<int, ulong> BaseDestroyed;
    internal event Action<uint> UltimateReleased;
    internal event Action<uint, bool, ulong> AttackStarted;

    private readonly List<Unit> units = new();
    private readonly Dictionary<ulong, Unit> byActor = new();
    private readonly List<Volley> pending = new();
    private readonly Dictionary<ulong, int> actorSlots = new();
    private readonly Dictionary<int, ulong> defeated = new();
    private readonly FormCombatWorld world;
    private readonly FormAttack tower =
        new() { enabled = true,  name = "基地防卫", flight = "straight", limitedRange = true,
                  speed = 32, radius = .12f, effects = Array.Empty<FormMechanic>() };
    private readonly float towerInterval;
    private readonly Func<int, int, FixedString128Bytes> formId;
    private uint nextId;
    private long ticks;
    private double accumulator;

    internal readonly struct UnitSnapshot
    {
        internal readonly uint Id;
        internal readonly int Slot, DeckIndex;
        internal readonly byte Team;
        internal readonly Vector2 Position, Facing;
        internal readonly float Health, DeployRemaining, Sp, MaxSp, UltRemaining;
        internal readonly TdUltState UltState;
        internal readonly ulong Target;
        internal readonly bool Attacking;
        internal UnitSnapshot(Unit u)
        {
            Id = u.Id;
            Slot = u.Slot;
            Team = u.Team;
            DeckIndex = u.DeckIndex;
            Position = u.Position;
            Facing = u.Facing;
            Health = u.Health;
            DeployRemaining = u.DeployRemaining;
            Sp = u.Sp;
            MaxSp = u.MaxSp;
            UltRemaining = u.UltRemaining;
            UltState = u.UltState;
            Target = u.Target;
            Attacking = u.Attacking;
        }
    }

    internal readonly struct PlayerSnapshot
    {
        internal readonly int Slot;
        internal readonly byte Team;
        internal readonly float Elixir, BaseHealth;
        internal readonly IReadOnlyList<int> Hand;
        internal readonly IReadOnlyList<float> HandCooldown;
        internal PlayerSnapshot(Player p)
        {
            Slot = p.Slot;
            Team = p.Team;
            Elixir = p.Elixir;
            BaseHealth = p.BaseHealth;
            Hand = new List<int>(p.Hand).AsReadOnly();
            HandCooldown = new List<float>(p.HandCooldown).AsReadOnly();
        }
    }

    internal (double Time, TdMatchPhase Phase, byte WinnerTeam, IReadOnlyList<UnitSnapshot> Units,
              IReadOnlyList<PlayerSnapshot> Players) CaptureSnapshot()
    {
        var live = new List<UnitSnapshot>(units.Count);
        foreach (var u in units)
            if (u.Health > 0) live.Add(new UnitSnapshot(u));
        var players = new List<PlayerSnapshot>(Players.Count);
        foreach (var p in Players)
            players.Add(new PlayerSnapshot(p));
        return (Time, Phase, WinnerTeam, live.AsReadOnly(), players.AsReadOnly());
    }

    internal TdSimulation(ITdBoardMap map, IReadOnlyList<IReadOnlyList<FormCombat>> decks = null, float baseHealth = DefaultBaseHealth,
                          float towerDamage = 34, float towerRange = 7f, float towerInterval = .85f,
                          Func<int, int, FixedString128Bytes> formId = null, double battleDuration = BattleDurationSeconds,
                          TdAiDifficulty aiDifficulty = TdAiDifficulty.Normal)
    {
        Map = map ?? throw new ArgumentNullException(nameof(map));
        if (decks != null && decks.Count != map.PlayerCount) throw new ArgumentException("卡组与玩家数不一致。");
        if (!(baseHealth > 0 && towerDamage >= 0 && towerRange >= 0 && towerInterval > 0))
            throw new ArgumentOutOfRangeException(nameof(baseHealth));
        if (!(battleDuration > 0) || double.IsInfinity(battleDuration)) throw new ArgumentOutOfRangeException(nameof(battleDuration));
        this.aiDifficulty = aiDifficulty;
        double firstDeploy;
        (aiElixirRate, firstDeploy, aiDeployInterval, aiUltimateDelay) = aiDifficulty switch
        {
            TdAiDifficulty.Easy => (.68f, 3d, 4.5d, 2.5d),
            TdAiDifficulty.Normal => (.82f, 2d, 3.2d, 1.2d),
            TdAiDifficulty.Hard => (1f, 1d, 2d, .15d),
            _ => throw new ArgumentOutOfRangeException(nameof(aiDifficulty))
        };
        this.battleDuration = battleDuration;
        BaseMaxHealth = baseHealth;
        tower.damage = towerDamage;
        tower.distance = towerRange;
        this.towerInterval = towerInterval;
        this.formId = formId;
        var players = new Player[map.PlayerCount];
        for (int i = 0; i < players.Length; i++)
            players[i] = new Player(i, map.TeamForSlot(i), baseHealth, decks?[i]) { NextAiDeploy = firstDeploy };
        Players = Array.AsReadOnly(players);
        Units = units.AsReadOnly();
        world = new FormCombatWorld(FormCombatWorld.TdScope, () => Time, Actors, null, map.Travel,
            (from, to) => map.Clear(from, to), e => Vfx?.Invoke(e), map.CanStand, MoveActor, Heal,
            areaBounds: () => map.WorldBounds, damageActorEx: Damage,
            selfSacrifice: (actor, ratio) =>
            {
                if (byActor.TryGetValue(actor.Id, out var u))
                    u.Health = Math.Max(1, u.Health - u.Form.health * ratio);
            },
            tdPassives: id => byActor.TryGetValue(id, out var u) ? u.Card.passives : null,
            tdBacklash: (owner, delay) =>
            {
                if (byActor.TryGetValue(owner.Id, out var u)) u.Cooldown += delay;
            },
            tdSourceActive: SourceActive, tdTargetActive: id => TargetOf(id).HasValue);
    }

    private bool SourceActive(ulong id)
    {
        int slot;
        if (FormCombatWorld.IsTdBase(id)) slot = (int)(uint)id;
        else if (!actorSlots.TryGetValue(id, out slot)) return false;
        // Already-released attacks finish this tick before an eliminated slot is swept.
        return (uint)slot < Players.Count && (Players[slot].Alive || defeated.ContainsKey(slot));
    }

    private static bool Reject(string message, out string reason)
    {
        reason = message;
        return false;
    }

    internal bool TryDeployCard(int slot, int handIndex, Vector2 worldPos, out string reason)
        => DeployCard(slot, handIndex, null, worldPos, out reason);

    internal bool TryDeployCard(int slot, int handIndex, int deckIndex, Vector2 worldPos, out string reason)
        => DeployCard(slot, handIndex, deckIndex, worldPos, out reason);

    private bool DeployCard(int slot, int handIndex, int? expectedDeckIndex, Vector2 worldPos, out string reason)
    {
        if (Phase != TdMatchPhase.Battle || (uint)slot >= Players.Count || !Players[slot].Alive)
            return Reject("当前无法部署。", out reason);
        var p = Players[slot];
        if ((uint)handIndex >= p.Hand.Count)
            return Reject("手牌已变化，请重新选卡。", out reason);
        int index = p.Hand[handIndex];
        if (expectedDeckIndex.HasValue && expectedDeckIndex.Value != index)
            return Reject("手牌已变化，请重新选卡。", out reason);
        if (p.HandCooldown[handIndex] > .00001f)
            return Reject("手牌尚未就绪。", out reason);
        var card = p.Deck[index].tdCard;
        if (p.Elixir < card.cost) return Reject("圣水不足。", out reason);
        if (!Map.TryWorldToCell(worldPos, out int cell) || !Map.IsDeployable(slot, cell))
            return Reject("超出部署领地。", out reason);
        Vector2 center = Map.CanStand(worldPos, card.unitRadius) ? worldPos : Map.CellToWorld(cell);
        if (!Map.CanStand(center, card.unitRadius))
        {
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < Map.CellCount; i++)
            {
                var candidate = Map.CellToWorld(i);
                float d = (candidate - worldPos).sqrMagnitude;
                if (d >= nearest || !Map.IsDeployable(slot, i) || !Map.CanStand(candidate, card.unitRadius)) continue;
                nearest = d;
                center = candidate;
            }
            if (float.IsPositiveInfinity(nearest)) return Reject("单位无法在此站立。", out reason);
            var delta = worldPos - center;
            var clamped = center + delta.normalized * Map.Travel(center, delta, delta.magnitude, card.unitRadius);
            if (Map.TryWorldToCell(clamped, out int safe) && Map.IsDeployable(slot, safe) && Map.CanStand(clamped, card.unitRadius))
                center = clamped;
        }
        var locations = new Vector2[card.unitCount];
        Vector2 forward = (TdBoardMap.TdArenaCenter - center).normalized;
        float spread = card.unitCount > 1 ? card.unitRadius / Mathf.Sin(Mathf.PI / card.unitCount) : 0;
        for (int i = 0; i < locations.Length; i++)
        {
            var dir = FormCombatGeometry.Rotate(forward, 2 * Mathf.PI * i / card.unitCount);
            locations[i] = center + dir * Map.Travel(center, dir, spread, card.unitRadius);
            if (!Map.CanStand(locations[i], card.unitRadius)) return Reject("阵型超出棋盘。", out reason);
        }
        var assetId = card.BuiltInCardId != null ? new FixedString128Bytes(card.BuiltInCardId) : formId?.Invoke(slot, index) ?? default;
        p.Play(handIndex);
        foreach (Vector2 point in locations)
        {
            var unit = new Unit(++nextId, p, index, point, forward, assetId);
            units.Add(unit);
            byActor.Add(unit.ActorId, unit);
            actorSlots.Add(unit.ActorId, slot);
        }
        reason = "";
        return true;
    }

    internal bool TryTriggerUltimate(int slot, uint unitId, out string reason)
        => TriggerUltimate(slot, unitId, false, out reason);

    private bool TriggerUltimate(int slot, uint unitId, bool automatic, out string reason)
    {
        if (Phase != TdMatchPhase.Battle || !byActor.TryGetValue(FormCombatWorld.TdUnitActorId(unitId), out var u) ||
            u.Slot != slot || !Players[slot].Alive || u.Health <= 0 || u.DeployRemaining > 0 || u.UltState != TdUltState.Ready || u.Sp < u.MaxSp)
            return Reject("单位归属、部署状态或技力不满足释放条件。", out reason);
        var ult = u.Card.ultimate;
        var target = ult.ultimateType == "instant" ? UltimateTarget(u, automatic) : null;
        if (ult.ultimateType == "instant" && !target.HasValue && ult.instantAttack.ResolveAttack().HasAllyEffects)
            return Reject("没有可支援的友军。", out reason);
        if (automatic && ult.ultimateType == "instant" && !target.HasValue)
            return Reject("射程内没有合适的目标。", out reason);
        u.Sp = 0;
        u.ReadySeconds = 0;
        if (ult.ultimateType == "duration")
        {
            u.UltState = TdUltState.Active;
            u.UltRemaining = ult.duration;
            UltimateReleased?.Invoke(u.Id);
            var host = new FormAttack { enabled = true, effects = ult.durationEffects };
            world.Trigger(u.Caster(ultimate: true), host, false, "release", u.Position, u.Facing);
        }
        else
        {
            u.UltState = TdUltState.Charging;
            if (target.HasValue && (target.Value.Position - u.Position).sqrMagnitude > .00001f)
                u.Facing = (target.Value.Position - u.Position).normalized;
            UltimateReleased?.Invoke(u.Id);
            BeginCast(u, ult.instantAttack, target, true);
        }
        reason = "";
        return true;
    }

    internal void Step(float dt)
    {
        if (!FormMechanic.Within(dt, 0, float.MaxValue)) throw new ArgumentOutOfRangeException(nameof(dt));
        accumulator += dt;
        // Step receives floats. Decimal frame partitions such as 1.8f + .2f
        // differ from 2f by a few ulps; retain the fractional remainder.
        while (accumulator + 1e-6 >= .05 && Phase == TdMatchPhase.Battle)
        {
            accumulator -= .05;
            float rate = Time < DoubleElixirAt ? ElixirPerSecond : 2 * ElixirPerSecond;
            Time = ++ticks * .05d;
            foreach (var p in Players)
            {
                if (!p.Alive) continue;
                p.Recover(TickSeconds, p.AutoTriggerUlt ? rate * aiElixirRate : rate);
                if (p.AutoTriggerUlt && Time + 1e-9 >= p.NextAiDeploy)
                {
                    p.NextAiDeploy = Time + aiDeployInterval;
                    DeployAi(p);
                }
            }
            // Account for the elapsed tick before any unit can charge another through a hit.
            foreach (var u in units)
                u.ReadySeconds = u.UltState == TdUltState.Ready ? u.ReadySeconds + .05d : 0;
            foreach (var u in units)
                if (u.Health > 0 && Phase == TdMatchPhase.Battle) Advance(u);
            AdvanceVolleys();
            foreach (var p in Players)
                if (p.Alive && Phase == TdMatchPhase.Battle) Defend(p);
            if (Phase == TdMatchPhase.Battle) world.Tick(TickSeconds);
            if (defeated.Count > 0) ResolveDefeats();
            units.RemoveAll(u => u.Health <= 0);
            if (Time >= battleDuration && Phase == TdMatchPhase.Battle) ResolveTimeout();
        }
    }

    private void ResolveTimeout()
    {
        var totals = new Dictionary<byte, double>();
        foreach (var p in Players)
            if (p.Alive)
            {
                totals.TryGetValue(p.Team, out double health);
                totals[p.Team] = health + p.BaseHealth;
            }
        double best = 0;
        WinnerTeam = 0;
        foreach (var team in totals)
        {
            if (team.Value > best) { best = team.Value; WinnerTeam = team.Key; }
            else if (team.Value == best) WinnerTeam = 0;
        }
        Phase = TdMatchPhase.Results;
    }

    private void DeployAi(Player p)
    {
        int hand = p.AiHand;
        var form = p.Deck[p.Hand[hand]];
        // Save for the next card in the rotation, including expensive frontliners.
        if (p.HandCooldown[hand] > .00001f || p.Elixir < form.tdCard.cost) return;
        Vector2 origin = Map.BaseWorldPosition(p.Slot);
        Vector2 target = origin;
        float nearest = float.PositiveInfinity;
        void Consider(Vector2 point)
        {
            float d = (point - origin).sqrMagnitude;
            if (d >= nearest) return;
            nearest = d;
            target = point;
        }
        foreach (var enemy in Players)
            if (enemy.Alive && enemy.Team != p.Team) Consider(Map.BaseWorldPosition(enemy.Slot));
        foreach (var u in units)
            if (u.Health > 0 && u.Team != p.Team) Consider(u.Position);

        Vector2 front = origin;
        float distance = float.PositiveInfinity;
        float radius = form.tdCard.unitRadius;
        for (int i = 0; i < Map.CellCount; i++)
        {
            if (!Map.IsDeployable(p.Slot, i)) continue;
            Vector2 cell = Map.CellToWorld(i);
            float d = (target - cell).sqrMagnitude;
            if (d >= distance || !Map.CanStand(cell, radius)) continue;
            distance = d;
            front = cell;
        }
        if (float.IsPositiveInfinity(distance)) return;
        Vector2 position = front;
        Vector2 retreat = origin - front;
        float backline = form.role is "sniper" or "medic" ? 3f : 0f;
        float setback = aiDifficulty switch
        {
            TdAiDifficulty.Easy => retreat.magnitude * .35f,
            TdAiDifficulty.Normal => 1.5f + backline,
            _ => backline
        };
        if (setback > 0)
        {
            float travel = Map.Travel(front, retreat, Math.Min(setback, retreat.magnitude), radius);
            Vector2 direction = retreat.normalized;
            // A cell touching our altar can be walkable but unavailable for deployment.
            // Keep as much of the requested setback as the territory allows.
            for (; travel > 0; travel -= .15f)
            {
                Vector2 candidate = front + direction * travel;
                if (!Map.TryWorldToCell(candidate, out int cell) || !Map.IsDeployable(p.Slot, cell)) continue;
                position = candidate;
                break;
            }
        }
        if (TryDeployCard(p.Slot, hand, position, out _)) p.AiHand = (hand + 1) % p.Hand.Count;
    }

    private void Advance(Unit u)
    {
        if (u.DeployRemaining > 0)
        {
            u.DeployRemaining = u.DeployRemaining <= TickSeconds + .000001f ? 0 : u.DeployRemaining - TickSeconds;
            return;
        }
        u.Cooldown -= TickSeconds;
        var ult = u.Card.ultimate;
        if (u.UltState == TdUltState.Active)
        {
            u.UltRemaining = Math.Max(0, u.UltRemaining - TickSeconds);
            if (u.UltRemaining <= .00001f)
            {
                u.UltRemaining = 0;
                u.Sp = 0;
                u.UltState = TdUltState.Charging;
            }
        }
        else if (ult.spRecovery == "auto")
            Charge(u, ult.spPerSecond * TickSeconds);
        if (!Players[u.Slot].Alive) return;
        if (Players[u.Slot].AutoTriggerUlt && u.UltState == TdUltState.Ready && u.ReadySeconds + 1e-9 >= aiUltimateDelay)
            TriggerUltimate(u.Slot, u.Id, true, out _);
        if (u.Health <= 0 || Phase != TdMatchPhase.Battle) return;
        var target = FindTarget(u, true);
        u.Target = target?.Id ?? FormCombatWorld.NoActor;
        if (!target.HasValue)
        {
            u.Attacking = false;
            return;
        }
        var t = target.Value;
        float range = u.Card.attackRange + (u.UltState == TdUltState.Active ? ult.rangeBonus : 0);
        var basic = u.Card.basicAttack;
        var skill = u.UltState == TdUltState.Active ? u.EnhancedAttack : basic.ResolveAttack();
        bool supporting = u.Card.targetRule == "ally_support" && t.Team == u.Team;
        bool follow = supporting && (FormCombatWorld.IsTdBase(t.Id) || t.Health >= t.MaxHealth && !BuffsAllies(skill));
        float reach = follow ? .75f + t.Radius : AttackReach(skill, range, t, supporting);
        var delta = t.Position - u.Position;
        if (delta.sqrMagnitude > .00001f) u.Facing = delta.normalized;
        bool inRange = delta.sqrMagnitude <= reach * reach && Map.Clear(u.Position, t.Position);
        // Keep a valid combat lock through the half-cell hysteresis band while chasing.
        u.Attacking = !follow && (inRange || u.Attacking && delta.magnitude <= reach + .5f);
        if (!inRange)
        {
            Walk(u, t.Position);
            return;
        }
        if (!u.Attacking || u.Cooldown > .00001f || world.Disarmed(u.ActorId)) return;
        bool active = u.UltState == TdUltState.Active;
        float speed = active ? ult.attackSpeedMultiplier : 1;
        u.Cooldown = skill.SlotLock(basic.isRanged) * world.AttackTimeScale(u.ActorId) / speed;
        bool multi = active && ult.extraTargets > 0 && !skill.fieldOnly;
        var hits = multi && !basic.isRanged ? new Dictionary<int, HashSet<ulong>>() : null;
        BeginCast(u, basic, t, false, hits);
        if (multi)
        {
            var extras = Actors();
            extras.RemoveAll(a => a.Id == t.Id || a.Id == u.ActorId || a.Immune ||
                                  u.Card.targetRule == "ally_support" && FormCombatWorld.IsTdBase(a.Id) ||
                                  (supporting ? a.Team != u.Team || a.Health >= a.MaxHealth && !BuffsAllies(skill) : a.Team == u.Team) ||
                                  u.Card.targetRule == "buildings_only" && !FormCombatWorld.IsTdBase(a.Id) ||
                                  Vector2.Distance(u.Position, a.Position) > AttackReach(skill, range, a, supporting) ||
                                  !Map.Clear(u.Position, a.Position));
            extras.Sort((a, b) => CompareDistance(u.Position, a, b));
            for (int i = 0; i < Math.Min(ult.extraTargets, extras.Count); i++)
                BeginCast(u, basic, extras[i], false, hits, extra: true);
        }
        if (ult.spRecovery == "offensive") Charge(u, ult.spPerAttack);
    }

    private void Charge(Unit u, float amount)
    {
        if (u.UltState != TdUltState.Charging || u.DeployRemaining > 0) return;
        u.Sp = Math.Min(u.MaxSp, u.Sp + amount);
        if (u.Sp >= u.MaxSp)
            u.UltState = TdUltState.Ready;
    }
    private static int CompareDistance(Vector2 p, FormCombatWorld.Actor a, FormCombatWorld.Actor b)
    {
        int order = (a.Position - p).sqrMagnitude.CompareTo((b.Position - p).sqrMagnitude);
        return order != 0 ? order : a.Id.CompareTo(b.Id);
    }
    private static bool BuffsAllies(FormAttack skill) => Array.Exists(skill.effects,
        e => e.IsAllyShield || e.Visual is FormVisual.haste or FormVisual.power or FormVisual.quick);

    private static float AttackReach(FormAttack skill, float range, FormCombatWorld.Actor actor, bool supporting)
    {
        float reach = range + actor.Radius;
        if (supporting)
            foreach (var e in skill.effects)
                if (e.trigger == "release" && !skill.IsTrackedHeal(e) &&
                    e.Visual is FormVisual.heal or FormVisual.power or FormVisual.haste or FormVisual.quick)
                    reach = Math.Min(reach, e.radius > 0 ? e.radius : ArenaSupportRules.BuffRadius);
        return reach;
    }

    private static bool SelfUltimate(TdCardAttack attack) => attack.damage == 0 && attack.effects?.Length > 0 &&
        Array.TrueForAll(attack.effects, e => e.trigger == "release" && !e.IsAllyShield &&
            e.Visual is FormVisual.shield or FormVisual.cleanse or FormVisual.recall or
                FormVisual.haste or FormVisual.power or FormVisual.quick);

    private FormCombatWorld.Actor? UltimateTarget(Unit u, bool requireRange)
    {
        var attack = u.Card.ultimate.instantAttack;
        var skill = attack.ResolveAttack();
        bool selfBuff = SelfUltimate(attack);
        if (selfBuff && !BuffsAllies(skill)) return UnitActor(u);
        bool friendly = selfBuff || skill.HasAllyEffects || attack.damage == 0 &&
            Array.Exists(skill.effects, e => e.Visual is FormVisual.heal or FormVisual.haste or FormVisual.power or FormVisual.quick);
        FormCombatWorld.Actor? nearest = null;
        foreach (var actor in Actors())
        {
            if (actor.Immune || (actor.Team == u.Team) != friendly ||
                friendly && (actor.Id == u.ActorId || FormCombatWorld.IsTdBase(actor.Id))) continue;
            if (requireRange && (Vector2.Distance(u.Position, actor.Position) >
                AttackReach(skill, attack.isRanged ? skill.distance : skill.reach, actor, friendly) ||
                !Map.Clear(u.Position, actor.Position))) continue;
            if (actor.Id == u.Target) return actor;
            if (!nearest.HasValue || CompareDistance(u.Position, actor, nearest.Value) < 0) nearest = actor;
        }
        return nearest ?? (selfBuff ? UnitActor(u) : (FormCombatWorld.Actor?)null);
    }
    private FormCombatWorld.Actor? FindTarget(Unit u, bool lockAttack)
    {
        var c = u.Card;
        float range = c.attackRange + (u.UltState == TdUltState.Active ? c.ultimate.rangeBonus : 0);
        if (lockAttack && u.Attacking && c.targetRule == "nearest_any" &&
            TargetOf(u.Target) is FormCombatWorld.Actor locked && !locked.Immune && locked.Team != u.Team &&
            Vector2.Distance(u.Position, locked.Position) <= range + locked.Radius + .5f)
            return locked;
        FormCombatWorld.Actor? enemy = null, building = null, ally = null, hurt = null;
        foreach (var a in Actors())
        {
            if (a.Id == u.ActorId || a.Immune) continue;
            bool seen = (a.Position - u.Position).sqrMagnitude <= c.aggroRange * c.aggroRange;
            if (a.Team != u.Team)
            {
                if (FormCombatWorld.IsTdBase(a.Id))
                    Keep(ref building, a);
                else if (seen)
                    Keep(ref enemy, a);
            }
            else if (!FormCombatWorld.IsTdBase(a.Id))
            {
                Keep(ref ally, a);
                if (seen && a.Health < a.MaxHealth) Keep(ref hurt, a);
            }
        }
        return c.targetRule switch
        {
            "buildings_only" => building,
            "ally_support" => hurt ?? ally ?? (c.basicAttack.damage > 0 ? enemy ?? building : BaseActor(Players[u.Slot])),
            _ => enemy ?? building
        };
        void Keep(ref FormCombatWorld.Actor? best, FormCombatWorld.Actor a)
        {
            if (!best.HasValue || CompareDistance(u.Position, a, best.Value) < 0) best = a;
        }
    }

    private void Walk(Unit u, Vector2 goal)
    {
        float factor = world.Movement(u.ActorId, u.Team, u.Position, u.Card.unitRadius);
        if (factor <= 0 || !Map.TryWorldToCell(goal, out int cell)) return;
        var waypoint =
            Map.Clear(u.Position, goal, u.Card.unitRadius) ? goal : Map.NextStep(u.Position, cell, u.Card.unitRadius);
        // At the last usable grid center, move continuously toward the actual contact point.
        if ((waypoint - u.Position).sqrMagnitude < .0001f && Map.Clear(u.Position, goal))
        {
            var toward = goal - u.Position;
            waypoint = u.Position + toward.normalized * Map.Travel(u.Position, toward, toward.magnitude, u.Card.unitRadius);
        }
        var offset = waypoint - u.Position;
        var direction = offset.normalized;
        var separation = Vector2.zero;
        foreach (var other in units)
        {
            if (other == u || other.Health <= 0) continue;
            var delta = u.Position - other.Position;
            float d = delta.magnitude, gap = u.Card.unitRadius + other.Card.unitRadius;
            if (d < gap)
                separation += (d > .0001f ? delta / d : (u.Id < other.Id ? Vector2.left : Vector2.right)) * (1 - d / gap);
        }
        direction = (direction + Vector2.ClampMagnitude(separation, .55f)).normalized;
        float speed = 3f * u.Form.move * factor * (u.UltState == TdUltState.Active ? u.Card.ultimate.moveMultiplier : 1);
        float step = Map.Travel(u.Position, direction, Math.Min(offset.magnitude, speed * TickSeconds), u.Card.unitRadius);
        if (step <= .0001f)
        {
            direction = offset.normalized;
            step = Map.Travel(u.Position, direction, Math.Min(offset.magnitude, speed * TickSeconds), u.Card.unitRadius);
        }
        u.Position += direction * step;
    }

    private void BeginCast(Unit u, TdCardAttack attack, FormCombatWorld.Actor? target, bool ultimate,
                           Dictionary<int, HashSet<ulong>> hits = null, bool extra = false)
    {
        bool active = !ultimate && u.UltState == TdUltState.Active;
        var mod = u.Card.ultimate;
        var skill = active ? u.EnhancedAttack : attack.ResolveAttack();
        var aim = target?.Position ?? u.Position + u.Facing * (attack.isRanged ? skill.distance : skill.reach);
        float timeScale = world.AttackTimeScale(u.ActorId) / (active ? mod.attackSpeedMultiplier : 1);
        int count = attack.isRanged ? Math.Max(1, skill.burstCount) : Math.Max(1, skill.MeleeStrikes);
        var volley = new Volley { Unit = u,
                                  Caster = u.Caster(active ? mod.damageMultiplier : 1, ultimate),
                                  Skill = skill, Extra = extra, MeleeHits = hits,
                                  Aim = aim,
                                  Ranged = attack.isRanged,
                                  Reach = skill.reach,
                                  Target = target?.Id ?? FormCombatWorld.NoActor,
                                  Count = count,
                                  Interval = (attack.isRanged ? skill.burstInterval : skill.active / count) * timeScale,
                                  Next = Time + (ultimate ? 0 : skill.windup * timeScale) };
        AttackStarted?.Invoke(u.Id, ultimate, volley.Target);
        if (ultimate) AdvanceVolley(volley);
        if (volley.Index < volley.Count) pending.Add(volley);
    }

    private void AdvanceVolley(Volley v)
    {
        var u = v.Unit;
        while (v.Index < v.Count && Time + .000001 >= v.Next && u.Health > 0 && Phase == TdMatchPhase.Battle)
        {
            var origin = u.Position;
            var heading = (v.Aim - origin).normalized;
            if (heading.sqrMagnitude == 0) heading = u.Facing;
            if (v.Index == 0 && !v.Extra)
            {
                if (world.TryReleaseField(v.Caster, v.Skill, v.Aim, heading, v.Cast))
                {
                    v.Index = v.Count;
                    break;
                }
                if (!v.Ranged && v.Skill.ActionVisual == FormVisual.dash)
                {
                    origin += heading * Map.Travel(origin, heading, v.Skill.DashDistance, u.Card.unitRadius);
                    u.Position = origin;
                }
                world.Trigger(v.Caster, v.Skill, v.Ranged, "release", origin, heading, cast: v.Cast);
            }
            if (v.Ranged)
                world.Fire(v.Caster, v.Skill, origin, v.Aim, heading, v.Cast);
            else
            {
                HashSet<ulong> struck = null;
                if (v.MeleeHits != null && !v.MeleeHits.TryGetValue(v.Index, out struck))
                    v.MeleeHits.Add(v.Index, struck = new HashSet<ulong>());
                world.Strike(v.Caster, v.Skill, origin, heading, v.Reach, 1f / v.Count, v.Cast,
                             struck, v.Extra ? v.Target : FormCombatWorld.NoActor);
            }
            v.Index++;
            v.Next += v.Interval;
        }
        if (v.Index == v.Count)
        {
            v.Cast.AllShotsFired = true;
            world.FinishCast(v.Cast);
        }
    }
    private void AdvanceVolleys()
    {
        for (int i = 0; i < pending.Count;)
        {
            var v = pending[i];
            if (v.Unit.Health > 0) AdvanceVolley(v);
            if (v.Unit.Health <= 0 || v.Index == v.Count)
                pending.RemoveAt(i);
            else
                i++;
        }
    }

    private FormCombatWorld.Actor UnitActor(Unit u) => new(u.ActorId, u.Team, u.Position, u.Card.unitRadius,
                                                           immune: u.DeployRemaining > 0, health: u.Health,
                                                           maxHealth: u.Form.health);
    private FormCombatWorld.Actor BaseActor(Player p) => new(FormCombatWorld.TdBaseActorId(p.Slot), p.Team,
                                                             Map.BaseWorldPosition(p.Slot), Map.BaseRadius,
                                                             health: p.BaseHealth, maxHealth: BaseMaxHealth);
    private FormCombatWorld.Actor? TargetOf(ulong id)
    {
        if (byActor.TryGetValue(id, out var u)) return UnitActor(u);
        if (FormCombatWorld.IsTdBase(id) && (uint)id < Players.Count && Players[(int)(uint)id].Alive)
            return BaseActor(Players[(int)(uint)id]);
        return null;
    }
    private List<FormCombatWorld.Actor> Actors()
    {
        var list = new List<FormCombatWorld.Actor>(units.Count + Players.Count);
        foreach (var u in units)
            if (u.Health > 0) list.Add(UnitActor(u));
        foreach (var p in Players)
            if (p.Alive) list.Add(BaseActor(p));
        return list;
    }
    private bool Heal(FormCombatWorld.Actor target, float amount)
    {
        if (!byActor.TryGetValue(target.Id, out var u) || u.Health >= u.Form.health) return false;
        u.Health = Math.Min(u.Form.health, u.Health + amount);
        return true;
    }
    private void MoveActor(FormCombatWorld.Actor target, Vector2 position)
    {
        if (byActor.TryGetValue(target.Id, out var u) && Map.CanStand(position, u.Card.unitRadius)) u.Position = position;
    }
    private bool Damage(FormCombatWorld.Caster caster, FormCombatWorld.Actor target, Vector2 at, Vector2 direction,
                        float amount, float push, bool direct, uint shot, bool damageTick, bool positiveHit)
    {
        if (Phase != TdMatchPhase.Battle) return false;
        if (byActor.TryGetValue(target.Id, out var u))
        {
            u.Health = Math.Max(0, u.Health - amount);
            if (u.Health <= 0)
            {
                Kill(u, caster.Id);
                return false;
            }
            bool enemyHit = positiveHit && !damageTick && u.Team != caster.Team;
            if (enemyHit && u.Card.ultimate.spRecovery == "defensive") Charge(u, u.Card.ultimate.spPerHit);
            if (amount > 0 || enemyHit)
                world.NotifyDamaged(u.Caster(), u.ActorId, u.Position, u.Health, u.Form.health, enemyHit);
            if (push > 0) u.Position += direction.normalized * Map.Travel(u.Position, direction, push, u.Card.unitRadius);
            return true;
        }
        if (!FormCombatWorld.IsTdBase(target.Id)) return false;
        var p = Players[(int)(uint)target.Id];
        if (!p.Alive) return false;
        p.BaseHealth = Math.Max(0, p.BaseHealth - amount);
        if (p.Alive) return true;
        world.Forget(target.Id);
        defeated.Add(p.Slot, caster.Id);
        return false;
    }

    internal bool Surrender(int slot)
    {
        if (Phase != TdMatchPhase.Battle || (uint)slot >= Players.Count) return false;
        var p = Players[slot];
        if (!p.Alive) return false;
        p.BaseHealth = 0;
        world.Forget(FormCombatWorld.TdBaseActorId(slot));
        defeated[slot] = FormCombatWorld.NoActor;
        ResolveDefeats();
        units.RemoveAll(u => u.Health <= 0);
        return true;
    }

    private void ResolveDefeats()
    {
        foreach (var p in Players)
        {
            if (!defeated.TryGetValue(p.Slot, out ulong killer)) continue;
            foreach (var unit in units)
                if (unit.Slot == p.Slot && unit.Health > 0) Kill(unit, killer);
            BaseDestroyed?.Invoke(p.Slot, killer);
        }
        defeated.Clear();
        world.RemoveEliminatedSources();
        byte winner = 0;
        foreach (var player in Players)
            if (player.Alive)
            {
                if (winner != 0 && player.Team != winner) return;
                winner = player.Team;
            }
        WinnerTeam = winner;
        Phase = TdMatchPhase.Results;
    }
    private void Kill(Unit u, ulong killer)
    {
        u.Health = 0;
        byActor.Remove(u.ActorId);
        world.Forget(u.ActorId);
        u.EnhancedAttack?.Release();
        UnitKilled?.Invoke(u.Id, killer);
    }
    private void Defend(Player p)
    {
        if (p.TowerCooldown > .00001f || tower.damage <= 0) return;
        var origin = Map.BaseWorldPosition(p.Slot);
        ulong id = FormCombatWorld.TdBaseActorId(p.Slot);
        Unit best = null;
        float distance = float.PositiveInfinity;
        bool threatened = false;
        foreach (var u in units)
        {
            if (u.Health <= 0 || u.DeployRemaining > 0 || u.Team == p.Team) continue;
            float d = (u.Position - origin).sqrMagnitude;
            bool attacking = u.Target == id && u.Attacking;
            if (d > tower.distance * tower.distance || !Map.Clear(origin, u.Position) || threatened && !attacking) continue;
            if (best == null || attacking && !threatened || d < distance)
            {
                best = u;
                distance = d;
                threatened = attacking;
            }
        }
        if (best == null) return;
        p.TowerCooldown = towerInterval;
        world.Fire(new FormCombatWorld.Caster(id, p.Team), tower, origin, best.Position,
                   best.Position == origin ? Vector2.right : (best.Position - origin).normalized);
    }

    public void Dispose()
    {
        world.Reset();
        pending.Clear();
        foreach (var unit in byActor.Values) unit.EnhancedAttack?.Release();
        byActor.Clear();
        actorSlots.Clear();
        Phase = TdMatchPhase.Results;
    }
}
