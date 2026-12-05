using System;

// Gameplay ceilings for a room. Pricing references remain based on the 200-point baseline.
internal readonly struct ArenaCompetitiveLimits
{
    internal const int BasePoints = 200;
    internal readonly double Scale, SpatialScale;
    internal ArenaCompetitiveLimits(int points)
    {
        Scale = Math.Max(.25d, (double)Math.Max(0, points) / BasePoints);
        SpatialScale = Math.Sqrt(Scale);
    }
    internal float Health => (float)(400 * Scale);
    internal float Move => (float)(1 + .25 * SpatialScale);
    internal int Dodges => Math.Max(1, Math.Min(6, (int)Math.Min(6d, Math.Floor(5 * SpatialScale))));
    internal float MinDodgeCooldown => (float)Math.Max(.4, 1.2 / SpatialScale);
    internal float MaxDodgeCooldown => (float)Math.Min(20, 8 * SpatialScale);
    internal int Passives => Math.Max(1, (int)Math.Min(40, Math.Floor(2 * SpatialScale)));
    internal int Pacts => Math.Max(1, (int)Math.Min(40, Math.Floor(2 * SpatialScale)));
    internal float DirectDamage => (float)(180 * Scale);
    internal float BurstDamage => (float)(216 * Scale);
    internal float BlastDamage => (float)(120 * Scale);
    internal float BlastRadius => (float)(3 * SpatialScale);
    internal float TrapDamage => (float)(60 * Scale);
    internal float TrapRadius => (float)(2.4 * SpatialScale);
    internal float AimedRange => (float)(12 * SpatialScale);
    internal float Heal => (float)(63 * Scale);
    internal float SupportRadius => (float)Math.Min(30, 6 * SpatialScale);
    internal float Haste => (float)Math.Min(1, .45 * SpatialScale);
    internal float Power => (float)Math.Min(1, .35 * SpatialScale);
    internal float AttackTimeReduction => (float)Math.Min(.9, .35 * SpatialScale);
    internal float RootSeconds => (float)SpatialScale;
    internal float CrippleSeconds => (float)Math.Min(30, 2 * SpatialScale);
    internal float ShieldSeconds => (float)(30 * SpatialScale);
    internal float DrainRatio => (float)Math.Min(1, .5 * SpatialScale);
    internal float MarkRatio => (float)Math.Min(1, .5 * SpatialScale);
    internal float RecallRatio => (float)Math.Min(1, .35 * SpatialScale);
    internal float DrainHeal => (float)(30 * Scale);
    internal float RecallHeal => (float)(45 * Scale);
}
