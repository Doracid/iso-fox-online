using System;

// Count connected participants, including eliminated teammates, rather than survivors.
internal static class TeamCompensation
{
    internal static (float Health, float Damage) Multipliers(int own, int opponents)
    {
        if (own <= 0 || opponents <= own) return (1f, 1f);
        float extra = (float)opponents / own - 1f;
        return (Math.Min(2.5f, 1f + .60f * extra), Math.Min(1.75f, 1f + .25f * extra));
    }
    internal static float PreserveHealthFraction(float current, float oldMaximum, float newMaximum)
        => current <= 0f ? 0f : Math.Min(newMaximum, newMaximum * current / Math.Max(.001f, oldMaximum));
}
