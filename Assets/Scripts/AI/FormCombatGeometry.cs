using UnityEngine;

internal static class FormCombatGeometry
{
    internal static bool HitsSector(Vector2 offset, Vector2 direction, float reach, float degrees, float radius)
    {
        if (offset.sqrMagnitude > (reach + radius) * (reach + radius))
            return false;
        float half = degrees * Mathf.Deg2Rad * 0.5f;
        if (Vector2.Dot(offset, direction) >= Mathf.Cos(half) * offset.magnitude)
            return true;

        float side = direction.x * offset.y - direction.y * offset.x;
        Vector2 edge = Rotate(direction, side < 0f ? -half : half);
        Vector2 nearest = edge * Mathf.Clamp(Vector2.Dot(offset, edge), 0f, reach);
        return (offset - nearest).sqrMagnitude <= radius * radius;
    }

    internal static bool HitsFormMelee(Vector2 offset, Vector2 direction, FormAttack skill, float reach, float radius)
        => skill.shape switch
        {
            "circle" => offset.sqrMagnitude <= (reach + radius) * (reach + radius),
            "thrust" => TryBulletContact(offset, direction, reach, skill.radius + radius, out _),
            _ => HitsSector(offset, direction, reach, skill.angle, radius)
        };

    internal static bool TryBulletContact(Vector2 offset, Vector2 direction, float step, float radius, out float contact)
    {
        float along = Vector2.Dot(offset, direction);
        float cross = direction.x * offset.y - direction.y * offset.x;
        float chordSquared = radius * radius - cross * cross;
        float chord = Mathf.Sqrt(Mathf.Max(0f, chordSquared));
        contact = Mathf.Max(0f, along - chord);
        return chordSquared >= 0f && along + chord >= 0f && contact <= step;
    }

    internal static Vector2 Rotate(Vector2 v, float angle)
    {
        float c = Mathf.Cos(angle), s = Mathf.Sin(angle);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    internal static Vector2 CurveOffset(Vector2 direction, float speed, float angularSpeed, float seconds)
    {
        float angle = angularSpeed * Mathf.Deg2Rad * seconds;
        float distance = speed * seconds;
        // Stable near zero; this also makes straight and curved motion join continuously.
        float forward = Mathf.Abs(angle) < .001f ? 1f - angle * angle / 6f : Mathf.Sin(angle) / angle;
        float side = Mathf.Abs(angle) < .001f ? angle * .5f - angle * angle * angle / 24f : (1f - Mathf.Cos(angle)) / angle;
        return distance * (direction * forward + new Vector2(-direction.y, direction.x) * side);
    }

    internal static Vector2 CurveVelocity(Vector2 direction, float speed, float angularSpeed, float seconds)
        => Rotate(direction, angularSpeed * Mathf.Deg2Rad * seconds) * speed;

    internal static Vector2 SmoothCorrection(Vector2 offset, Vector2 velocity, float seconds, float duration,
        out Vector2 derivative)
    {
        float u = Mathf.Clamp01(seconds / duration);
        derivative = ((6f * u * u - 6f * u) / duration) * offset + (3f * u * u - 4f * u + 1f) * velocity;
        return (2f * u * u * u - 3f * u * u + 1f) * offset + (u * u * u - 2f * u * u + u) * duration * velocity;
    }
}
