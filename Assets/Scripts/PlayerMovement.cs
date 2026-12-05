using UnityEngine;

[RequireComponent(typeof(Rigidbody2D), typeof(BoxCollider2D))]
public sealed class PlayerMovement : MonoBehaviour
{
    [SerializeField, Min(0f)] private float speed = 4.5f;

    private Rigidbody2D body;
    private Vector2 screenInput;

    public Vector2 ScreenInput => screenInput;

    private void Awake()
    {
        body = GetComponent<Rigidbody2D>();
    }

    private void Update()
    {
        screenInput = ReadScreenInput();
    }

    public static Vector2 ReadScreenInput()
    {
        bool right = Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow);
        bool left = Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow);
        bool up = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow);
        bool down = Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow);

        return new Vector2((right ? 1f : 0f) - (left ? 1f : 0f),
                           (up ? 1f : 0f) - (down ? 1f : 0f));
    }

    private void FixedUpdate()
    {
        body.linearVelocity = ToPlaneDirection(screenInput) * speed;
    }

    public static Vector2 ToPlaneDirection(Vector2 screenDirection)
    {
        Vector2 input = Vector2.ClampMagnitude(screenDirection, 1f);

        // Screen right and up follow the two perpendicular diagonals of the XY plane.
        return new Vector2(input.x + input.y, input.y - input.x) * Mathf.Sqrt(0.5f);
    }

    private void OnDisable()
    {
        screenInput = Vector2.zero;
        if (body != null)
            body.linearVelocity = Vector2.zero;
    }
}
