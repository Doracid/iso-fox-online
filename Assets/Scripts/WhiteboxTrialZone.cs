using UnityEngine;

[RequireComponent(typeof(SpriteRenderer))]
internal sealed class WhiteboxTrialZone : MonoBehaviour
{
    internal const string FormsUnavailable = "试验区内无法更换角色。";
    internal static WhiteboxTrialZone Active { get; private set; }

    private SpriteRenderer floor;
    internal Bounds GroundBounds => floor.bounds;

    private void Awake() => floor = GetComponent<SpriteRenderer>();

    private void OnEnable() => Active = this;

    private void OnDisable()
    {
        if (Active == this)
            Active = null;
    }

    internal static bool Contains(Vector2 position)
    {
        if (Active == null)
            return false;

        Bounds area = Active.GroundBounds;
        return area.Contains(new Vector3(position.x, position.y, area.center.z));
    }

    internal Vector3 MarkerPosition
    {
        get
        {
            Bounds area = floor.bounds;
            return area.max - new Vector3(1.4f, 1.4f, area.extents.z);
        }
    }
}
