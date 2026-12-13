using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class VehicleController : MonoBehaviour
{
    [Header("Car & Body")]
    [SerializeField] private Transform visualBody;
    [SerializeField] private LayerMask groundLayer = ~0;

    [Header("Forward & Reverse")]
    [SerializeField] private float forwardAccel = 28f;
    [SerializeField] private float maxForwardSpeed = 28f;
    [SerializeField] private float reverseAccel = 14f;
    [SerializeField] private float maxReverseSpeed = 9f;

    [Header("Speed-Based Steering")]
    [SerializeField] private float turnSpeed = 130f;
    [SerializeField] private float minSpeedToTurn = 0.25f;
    [Tooltip("X = normalized speed (0..1 of maxForwardSpeed), Y = steering multiplier (sharp when slow, slight when fast)")]
    [SerializeField] private AnimationCurve steerBySpeedCurve = new AnimationCurve(
        new Keyframe(0.0f, 0.0f),
        new Keyframe(0.08f, 1.35f),
        new Keyframe(0.35f, 1.0f),
        new Keyframe(1.0f, 0.35f)
    );

    [Header("Speed-Based Handbrake Slide")]
    [SerializeField] private float handbrakeForwardDecel = 5.5f;
    [SerializeField] private float handbrakeSlideLateralBoost = 6.5f;
    [SerializeField] private float normalSidewaysGrip = 6.5f;
    [SerializeField] private float handbrakeSidewaysGrip = 1.35f;

    [Header("Body Tilt")]
    [SerializeField] private float pitchAmount = 4f;
    [SerializeField] private float rollAmount = 7f;
    [SerializeField] private float tiltSmooth = 8f;

    [Header("Ground Check")]
    [SerializeField] private float rayLength = 2f;
    [SerializeField] private Vector3 rayOffset = new Vector3(0f, 0.5f, 0f);

    public float Speed => rb != null ? rb.velocity.magnitude : 0f;
    public bool IsGrounded { get; private set; }
    public bool IsHandbraking { get; private set; }

    private Rigidbody rb;
    private float moveInput;
    private float turnInput;
    private float currentPitch;
    private float currentRoll;
    private Vector3 lastLocalVel;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.centerOfMass = new Vector3(0f, -0.35f, 0f);
    }

    private void Update()
    {
        bool forwardHeld = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow);
        bool backwardHeld = Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow);
        bool leftHeld = Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow);
        bool rightHeld = Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow);

        if (forwardHeld && !backwardHeld) moveInput = 1f;
        else if (backwardHeld && !forwardHeld) moveInput = -1f;
        else moveInput = Input.GetAxisRaw("Vertical");

        if (rightHeld && !leftHeld) turnInput = 1f;
        else if (leftHeld && !rightHeld) turnInput = -1f;
        else turnInput = Input.GetAxisRaw("Horizontal");

        IsHandbraking = Input.GetKey(KeyCode.Space);

        UpdateBodyTilt();
    }

    private void FixedUpdate()
    {
        if (rb == null) return;

        IsGrounded = Physics.Raycast(
            transform.TransformPoint(rayOffset),
            -transform.up,
            rayLength,
            groundLayer,
            QueryTriggerInteraction.Ignore
        );

        if (!IsGrounded) return;

        Vector3 localVel = transform.InverseTransformDirection(rb.velocity);
        float speed = rb.velocity.magnitude;
        float speedRatio = Mathf.Clamp01(speed / Mathf.Max(0.1f, maxForwardSpeed));

        // Forward acceleration (stronger than reverse)
        if (moveInput > 0.01f && localVel.z < maxForwardSpeed)
        {
            float throttleScale = IsHandbraking ? 0.55f : 1f;
            float newZ = Mathf.MoveTowards(localVel.z, maxForwardSpeed, forwardAccel * moveInput * throttleScale * Time.fixedDeltaTime);
            ApplyLocalForwardVelocity(localVel, newZ);
            localVel.z = newZ;
        }
        // Reverse movement (slower/softer than forward)
        else if (!IsHandbraking && moveInput < -0.01f && localVel.z > -maxReverseSpeed)
        {
            float newZ = Mathf.MoveTowards(localVel.z, -maxReverseSpeed, reverseAccel * Mathf.Abs(moveInput) * Time.fixedDeltaTime);
            ApplyLocalForwardVelocity(localVel, newZ);
            localVel.z = newZ;
        }

        // Speed-based handbrake: bleeds forward momentum and kicks out a speed-scaled slide
        if (IsHandbraking)
        {
            float decelAmount = handbrakeForwardDecel * (0.4f + speedRatio) * Time.fixedDeltaTime;
            float brakedZ = Mathf.MoveTowards(localVel.z, 0f, decelAmount);
            ApplyLocalForwardVelocity(localVel, brakedZ);
            localVel.z = brakedZ;

            if (Mathf.Abs(turnInput) > 0.01f && speed > 1.5f)
            {
                float slideKick = -turnInput * handbrakeSlideLateralBoost * speedRatio;
                rb.AddForce(transform.right * (slideKick * rb.mass), ForceMode.Force);
            }
        }

        // Steering scales with speed: sharp at lower speeds, subtle at high speed
        if (Mathf.Abs(turnInput) > 0.01f && speed > minSpeedToTurn)
        {
            float curveFactor = steerBySpeedCurve != null ? steerBySpeedCurve.Evaluate(speedRatio) : (1.2f - speedRatio * 0.8f);
            float dir = localVel.z >= -0.1f ? 1f : -1f;
            float handbrakeTurnMult = IsHandbraking ? (1f + speedRatio * 0.65f) : 1f;
            float yawDelta = turnInput * dir * turnSpeed * curveFactor * handbrakeTurnMult * Time.fixedDeltaTime;
            rb.MoveRotation(rb.rotation * Quaternion.Euler(0f, yawDelta, 0f));
        }

        // Lateral grip: tight normally, loose during handbrake slide
        float grip = IsHandbraking ? handbrakeSidewaysGrip : normalSidewaysGrip;
        rb.AddForce(-transform.right * (localVel.x * grip * rb.mass), ForceMode.Force);
    }

    private void ApplyLocalForwardVelocity(Vector3 currentLocalVel, float newForwardZ)
    {
        Vector3 worldVel = transform.TransformDirection(new Vector3(currentLocalVel.x, currentLocalVel.y, newForwardZ));
        rb.velocity = new Vector3(worldVel.x, rb.velocity.y, worldVel.z);
    }

    private void UpdateBodyTilt()
    {
        if (visualBody == null || rb == null) return;

        Vector3 localVel = transform.InverseTransformDirection(rb.velocity);
        Vector3 accel = (localVel - lastLocalVel) / Mathf.Max(Time.deltaTime, 0.0001f);
        lastLocalVel = localVel;

        float targetPitch = Mathf.Clamp(-accel.z * 0.2f, -pitchAmount, pitchAmount);
        float targetRoll = Mathf.Clamp(localVel.x * 0.5f, -rollAmount, rollAmount);

        currentPitch = Mathf.Lerp(currentPitch, targetPitch, tiltSmooth * Time.deltaTime);
        currentRoll = Mathf.Lerp(currentRoll, targetRoll, tiltSmooth * Time.deltaTime);

        visualBody.localRotation = Quaternion.Euler(currentPitch, 0f, currentRoll);
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.cyan;
        Vector3 start = transform.TransformPoint(rayOffset);
        Gizmos.DrawLine(start, start - transform.up * rayLength);
    }
}