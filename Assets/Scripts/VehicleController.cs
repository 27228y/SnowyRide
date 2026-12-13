using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class VehicleController : MonoBehaviour
{
    [System.Serializable]
    public struct WheelVisual
    {
        public string name;
        [Tooltip("Front wheels: assign a parent pivot that steers on Y. Rear wheels can leave this null.")]
        public Transform steerPivot;
        [Tooltip("Mesh/object that spins around its local X axis.")]
        public Transform spinMesh;
        public float radius;
        public bool isFrontWheel;
        public bool isRightSide;
        [HideInInspector] public float currentSpinAngle;
        [HideInInspector] public float currentSteerAngle;
    }

    [Header("Car & Body")]
    [SerializeField] private Transform visualBody;
    [SerializeField] private LayerMask groundLayer = ~0;
    [Tooltip("Optional low/zero-friction material applied to colliders on this car to prevent seam snagging.")]
    [SerializeField] private PhysicMaterial lowFrictionSlideMaterial;
    [SerializeField] private bool logStuckCollisions = false;

    [Header("Wheels")]
    [SerializeField] private WheelVisual[] wheels = new WheelVisual[4];
    [SerializeField] private float maxSteerAngle = 28f;
    [SerializeField] private float steerSmoothSpeed = 12f;
    [SerializeField] private float wheelSpinMultiplier = 1f;
    [Tooltip("Extra spin multiplier when handbraking/sliding on snow.")]
    [SerializeField] private float handbrakeSpinMultiplier = 1.4f;

    [Header("Forward & Reverse")]
    [SerializeField] private float forwardAccel = 28f;
    [SerializeField] private float maxForwardSpeed = 28f;
    [SerializeField] private float reverseAccel = 14f;
    [SerializeField] private float maxReverseSpeed = 9f;
    [SerializeField] private float coastDecel = 4f;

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

    [Header("Ground Check & Anti-Stuck")]
    [SerializeField] private float rayLength = 2.5f;
    [SerializeField] private Vector3 rayOffset = new Vector3(0f, 0.6f, 0f);
    [SerializeField] private float groundCheckRadius = 0.25f;
    [Tooltip("Seconds of holding throttle with almost zero movement before applying a small unstick hop/nudge.")]
    [SerializeField] private float stuckTimeThreshold = 0.65f;
    [SerializeField] private float unstickNudgeForce = 8f;
    [SerializeField] private float unstickUpwardImpulse = 1.2f;

    public float Speed => rb != null ? rb.velocity.magnitude : 0f;
    public bool IsGrounded { get; private set; }
    public bool IsHandbraking { get; private set; }

    private Rigidbody rb;
    private float moveInput;
    private float turnInput;
    private float currentPitch;
    private float currentRoll;
    private Vector3 lastLocalVel;
    private float stuckTimer;
    private float unstickCooldown;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.centerOfMass = new Vector3(0f, -0.35f, 0f);
        rb.interpolation = RigidbodyInterpolation.Interpolate;

        if (lowFrictionSlideMaterial != null)
        {
            Collider[] cols = GetComponentsInChildren<Collider>();
            for (int i = 0; i < cols.Length; i++)
            {
                if (!cols[i].isTrigger)
                {
                    cols[i].sharedMaterial = lowFrictionSlideMaterial;
                }
            }
        }

        for (int i = 0; i < wheels.Length; i++)
        {
            if (wheels[i].radius <= 0.001f)
            {
                wheels[i].radius = 0.35f;
            }
        }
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

        if (unstickCooldown > 0f)
        {
            unstickCooldown -= Time.deltaTime;
        }

        UpdateBodyTilt();
        UpdateWheels();
    }

    private void FixedUpdate()
    {
        if (rb == null) return;

        Vector3 rayOrigin = transform.TransformPoint(rayOffset);
        bool rayHit = Physics.Raycast(rayOrigin, -transform.up, out _, rayLength, groundLayer, QueryTriggerInteraction.Ignore);
        bool sphereHit = Physics.CheckSphere(rayOrigin - transform.up * Mathf.Min(rayLength * 0.5f, 0.7f), groundCheckRadius, groundLayer, QueryTriggerInteraction.Ignore);
        IsGrounded = rayHit || sphereHit;

        Vector3 localVel = transform.InverseTransformDirection(rb.velocity);
        float speed = rb.velocity.magnitude;
        float speedRatio = Mathf.Clamp01(speed / Mathf.Max(0.1f, maxForwardSpeed));

        HandleAntiStuck(speed);

        if (!IsGrounded) return;

        // Forward acceleration using force so collisions resolve naturally
        if (moveInput > 0.01f && localVel.z < maxForwardSpeed)
        {
            float throttleScale = IsHandbraking ? 0.55f : 1f;
            rb.AddForce(transform.forward * (forwardAccel * moveInput * throttleScale * rb.mass), ForceMode.Force);
        }
        // Reverse acceleration
        else if (!IsHandbraking && moveInput < -0.01f && localVel.z > -maxReverseSpeed)
        {
            rb.AddForce(transform.forward * (-reverseAccel * Mathf.Abs(moveInput) * rb.mass), ForceMode.Force);
        }
        // Gentle coast damping along forward axis when no throttle is held
        else if (Mathf.Abs(moveInput) <= 0.01f)
        {
            rb.AddForce(-transform.forward * (localVel.z * coastDecel * rb.mass), ForceMode.Force);
        }

        // Speed-based handbrake: bleeds forward momentum and kicks out a speed-scaled slide
        if (IsHandbraking)
        {
            float decelForce = handbrakeForwardDecel * (0.4f + speedRatio);
            rb.AddForce(-transform.forward * (localVel.z * decelForce * rb.mass), ForceMode.Force);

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

    private void HandleAntiStuck(float currentSpeed)
    {
        bool tryingToMove = Mathf.Abs(moveInput) > 0.1f;
        if (tryingToMove && currentSpeed < 0.35f)
        {
            stuckTimer += Time.fixedDeltaTime;
            if (stuckTimer >= stuckTimeThreshold && unstickCooldown <= 0f)
            {
                float dirSign = Mathf.Sign(moveInput);
                rb.AddForce(transform.forward * (dirSign * unstickNudgeForce * rb.mass), ForceMode.Impulse);
                if (IsGrounded)
                {
                    rb.AddForce(Vector3.up * (unstickUpwardImpulse * rb.mass), ForceMode.Impulse);
                }
                stuckTimer = 0f;
                unstickCooldown = 0.8f;
            }
        }
        else
        {
            stuckTimer = Mathf.Max(0f, stuckTimer - Time.fixedDeltaTime * 2f);
        }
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

    private void UpdateWheels()
    {
        if (rb == null || wheels == null) return;

        float forwardSpeed = transform.InverseTransformDirection(rb.velocity).z;
        float targetSteer = turnInput * maxSteerAngle;

        for (int i = 0; i < wheels.Length; i++)
        {
            ref WheelVisual w = ref wheels[i];
            if (w.spinMesh == null) continue;

            if (w.isFrontWheel && w.steerPivot != null)
            {
                w.currentSteerAngle = Mathf.Lerp(w.currentSteerAngle, targetSteer, steerSmoothSpeed * Time.deltaTime);
                w.steerPivot.localRotation = Quaternion.Euler(0f, w.currentSteerAngle, 0f);
            }

            float effectiveSpeed = forwardSpeed * wheelSpinMultiplier;
            if (IsHandbraking && Mathf.Abs(moveInput) > 0.01f)
            {
                effectiveSpeed *= handbrakeSpinMultiplier;
            }

            float angularVelRad = effectiveSpeed / Mathf.Max(0.05f, w.radius);
            float deltaDeg = angularVelRad * Mathf.Rad2Deg * Time.deltaTime;
            w.currentSpinAngle = (w.currentSpinAngle + deltaDeg) % 360f;

            w.spinMesh.localRotation = Quaternion.Euler(w.currentSpinAngle, 0f, 0f);
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (logStuckCollisions)
        {
            Debug.Log($"[VehicleController] Hit '{collision.collider.name}' at speed {Speed:F2}", collision.collider);
        }
    }

    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.cyan;
        Vector3 start = transform.TransformPoint(rayOffset);
        Gizmos.DrawLine(start, start - transform.up * rayLength);
        Gizmos.DrawWireSphere(start - transform.up * Mathf.Min(rayLength * 0.5f, 0.7f), groundCheckRadius);
    }
}