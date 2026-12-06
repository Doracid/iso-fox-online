using UnityEngine;

internal static class TdPortalView
{
    internal static void Build(MapGeometry floor)
    {
        var center = CapitalLayout.TdPortal;
        var gold = new Color32(239, 186, 96, 245);
        var jade = new Color32(96, 207, 181, 240);
        var stone = new Color32(63, 83, 93, 255);
        Ring(2.44f, .11f, gold);
        Ring(1.78f, .09f, jade);
        // Two overlapping card silhouettes at the centre of the gathering seal.
        floor.Tile(new Rect(center.x - .62f, center.y - .35f, .81f, 1.1f), -.08f, jade);
        floor.Tile(new Rect(center.x - .19f, center.y - .65f, .81f, 1.1f), -.09f, gold);
        floor.Tile(new Rect(center.x - .10f, center.y - .56f, .63f, .92f), -.10f, stone);

        void Ring(float radius, float stroke, Color tint)
        {
            for (int i = 0; i < 48; i++)
            {
                var a = FormCombatGeometry.Rotate(Vector2.right, i * Mathf.PI / 24);
                var b = FormCombatGeometry.Rotate(Vector2.right, (i + 1) * Mathf.PI / 24);
                floor.Quad(Point(a, radius), Point(a, radius + stroke), Point(b, radius + stroke), Point(b, radius), tint);
            }
        }
        Vector3 Point(Vector2 direction, float radius) => new(center.x + direction.x * radius, center.y + direction.y * radius, -.06f);
    }
}
