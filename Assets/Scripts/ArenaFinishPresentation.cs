using System;

// Cosmetic time only: server time, physics and the network tick never slow down.
internal sealed class ArenaFinishPresentation
{
    internal const double Duration = 3.8d;
    internal const double RevealAt = .9d;
    internal const double HitStop = .1d;
    internal const double SlowUntil = .7d;
    private bool active;
    private double origin, initialLoss;

    internal static double Age(double until, double serverNow)
        => Math.Max(0d, serverNow - (until - Duration));

    internal void Begin(double age, double realtime)
    {
        active = true;
        origin = realtime - age;
        // Keep every existing animation timestamp continuous even on a late packet.
        initialLoss = age - Advance(age);
    }

    internal void Reset() => active = false;
    internal double AgeAt(double realtime) => active ? Math.Max(0d, realtime - origin) : 0d;
    internal double Offset(double realtime)
    {
        if (!active) return 0d;
        double age = AgeAt(realtime);
        return Math.Max(0d, age - Advance(age) - initialLoss);
    }
    internal float Scale(double realtime) => active ? Speed(AgeAt(realtime)) : 1f;

    internal static float Speed(double age)
    {
        if (age < HitStop) return 0f;
        if (age < SlowUntil) return .25f;
        return (float)Math.Min(1d, .25d + .75d * (age - SlowUntil) / (RevealAt - SlowUntil));
    }

    internal static double Advance(double age)
    {
        age = Math.Max(0d, age);
        if (age <= HitStop) return 0d;
        if (age <= SlowUntil) return (age - HitStop) * .25d;
        double recovery = Math.Min(age, RevealAt) - SlowUntil;
        return (SlowUntil - HitStop) * .25d + recovery * .25d
            + .75d * recovery * recovery / (2d * (RevealAt - SlowUntil))
            + Math.Max(0d, age - RevealAt);
    }
}
