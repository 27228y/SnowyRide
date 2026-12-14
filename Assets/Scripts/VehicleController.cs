using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class VehicleController : MonoBehaviour
{
    [System.Serializable]
    public struct WheelVisual
    {
        public string name;
        [Tooltip("Wheel pivot/mount transform. Front wheels steer around local Y.")]
        public Transform steerPivot;
        [Tooltip("Wheel mesh that spins around its local X axis.")]
        public Transform spinMesh;
        public float radius;
        public bool isFrontWheel;
        public bool isRightSide;

        [HideInInspector] public float currentSpinAngle;
        [HideInInspector] public float currentSteerAngle;
        [HideInInspector] public Vector3 restLocalPos;
        [HideInInspector] public Quaternion restLocalRot;
        [HideInInspector] public float currentSpringLength;
        [HideInInspector] public bool isGrounded;
    }

    [Header("References")]
    [SerializeField] private Transform visualBody;
    [SerializeField] private LayerMask groundLayer = ~0;

    [Header("Wheels (Keep Existing Assignments)")]
    [SerializeField] private WheelVisual[] wheels = new WheelVisual[4];
    [SerializeField] private float wheelSpinMultiplier = 1f;

    [Header("Suspension & Weight")]
    [Tooltip("How far above the wheel pivot the spring top mount sits.")]
    [SerializeField] private float suspensionRestDist = 0.35f;
    [Tooltip("Max compression/extension travel from rest.")]
    [SerializeField] private float suspensionTravel = 0.25f;
    [Tooltip("Spring stiffness (scaled by rb.mass automatically).")]
    [SerializeField] private float springStrength = 65f;
    [Tooltip("Suspension damper (absorbs hill bumps without bouncing).")]
    [SerializeField] private float springDamper = 9f;
    [Tooltip("Caps upward spring/damper spikes so bumps can't catapult the car.")]
    [SerializeField] private float maxSpringForce = 45f;
    [Tooltip("Extra downward acceleration to kill moon gravity.")]
    [SerializeField] private float extraGravity = 12f;
    [Tooltip("Pushes the car into the ground as speed increases.")]
    [SerializeField] private float downforce = 1.0f;

    [Header("Engine & Brakes (RWD)")]
    [SerializeField] private float acceleration = 39f;
    [SerializeField] private float reverseAcceleration = 18f;
    [SerializeField] private float maxSpeed = 35f;
    [SerializeField] private float maxReverseSpeed = 9f;
    [Tooltip("Low rolling resistance so the car slows down very gradually when W is released.")]
    [SerializeField] private float coastDrag = 0.25f;
    [Tooltip("Light braking drag while handbraking so you keep speed through the drift.")]
    [SerializeField] private float handbrakeForce = 2.8f;

    [Header("Steering, Grip & Drift")]
    [SerializeField] private float maxSteerAngle = 32f;
    [SerializeField] private float highSpeedSteerAngle = 20f;
    [SerializeField] private float steerSpeed = 12f;
    [Range(0.1f, 2.5f)]
    [SerializeField] private float frontTireGrip = 1.6f;
    [Range(0.1f, 2.5f)]
    [SerializeField] private float rearTireGrip = 1.4f;
    [Range(0.01f, 1f)]
    [SerializeField] private float handbrakeRearGrip = 0.08f;
    [Tooltip("How aggressively tires resist sideways slip.")]
    [SerializeField] private float lateralGripStrength = 32f;
    [Tooltip("Extra grip multiplier at high speeds to prevent sideways gliding.")]
    [SerializeField] private float highSpeedFrontGripBoost = 1.8f;
    [Tooltip("Yaw kick that swings the rear end out when steering + handbraking.")]
    [SerializeField] private float driftYawAssist = 6.5f;
    [Range(0f, 1f)]
    [Tooltip("How much engine power stays active during a handbrake drift (allows power-sliding with W + Space).")]
    [SerializeField] private float driftThrottleKeep = 0.65f;

    public float Speed => rb != null ? rb.velocity.magnitude : 0f;
    public bool IsGrounded { get; private set; }
    public bool IsHandbraking { get; private set; }

    private Rigidbody rb;
    private float throttleInput;
    private float steerInput;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        rb.useGravity = true;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.centerOfMass = new Vector3(0f, -0.35f, -0.1f);
        rb.angularDrag = 0.8f;

        for (int i = 0; i < wheels.Length; i++)
        {
            if (wheels[i].radius <= 0.01f)
            {
                wheels[i].radius = 0.35f;
            }

            if (wheels[i].steerPivot != null)
            {
                wheels[i].restLocalPos = wheels[i].steerPivot.localPosition;
                wheels[i].restLocalRot = wheels[i].steerPivot.localRotation;
            }
            else if (wheels[i].spinMesh != null)
            {
                wheels[i].restLocalPos = wheels[i].spinMesh.localPosition;
                wheels[i].restLocalRot = wheels[i].spinMesh.localRotation;
            }

            wheels[i].currentSpringLength = suspensionRestDist;
        }
    }

    private void Update()
    {
        throttleInput = Input.GetAxisRaw("Vertical");
        steerInput = Input.GetAxisRaw("Horizontal");
        IsHandbraking = Input.GetKey(KeyCode.Space);

        UpdateWheelVisuals();
    }

    private void FixedUpdate()
    {
        if (rb == null || wheels == null || wheels.Length == 0) return;

        float grav = IsGrounded ? extraGravity : extraGravity * 2f;
        rb.AddForce(Vector3.down * (grav * rb.mass), ForceMode.Force);

        if (IsGrounded)
        {
            rb.AddForce(-transform.up * (downforce * Speed * rb.mass), ForceMode.Force);
        }

        int groundedWheels = 0;
        float speedRatio = Mathf.Clamp01(Speed / Mathf.Max(1f, maxSpeed));
        float currentMaxSteer = Mathf.Lerp(maxSteerAngle, highSpeedSteerAngle, speedRatio);
        float wheelMassShare = rb.mass / wheels.Length;

        for (int i = 0; i < wheels.Length; i++)
        {
            ref WheelVisual w = ref wheels[i];

            float targetSteer = w.isFrontWheel ? steerInput * currentMaxSteer : 0f;
            w.currentSteerAngle = Mathf.Lerp(w.currentSteerAngle, targetSteer, steerSpeed * Time.fixedDeltaTime);

            Vector3 topMountLocal = w.restLocalPos + Vector3.up * suspensionRestDist;
            Vector3 topMountWorld = transform.TransformPoint(topMountLocal);

            float maxSpringLength = suspensionRestDist + suspensionTravel;
            float minSpringLength = Mathf.Max(0.02f, suspensionRestDist - suspensionTravel);
            // +0.12f buffer keeps tire grip active over tiny micro-bumps instead of dropping to zero
            float rayLength = maxSpringLength + w.radius + 0.12f;

            if (Physics.Raycast(topMountWorld, -transform.up, out RaycastHit hit, rayLength, groundLayer, QueryTriggerInteraction.Ignore))
            {
                w.isGrounded = true;
                groundedWheels++;

                // 1. SUSPENSION FORCE (only push when within actual spring travel)
                float rawSpringLength = hit.distance - w.radius;
                float springLength = Mathf.Clamp(rawSpringLength, minSpringLength, maxSpringLength);
                w.currentSpringLength = springLength;

                if (rawSpringLength <= maxSpringLength)
                {
                    float compression = suspensionRestDist - springLength;
                    Vector3 mountVel = rb.GetPointVelocity(topMountWorld);
                    float verticalVel = Vector3.Dot(transform.up, mountVel);

                    float springForce = Mathf.Clamp((compression * springStrength) - (verticalVel * springDamper), 0f, maxSpringForce);
                    if (springForce > 0f)
                    {
                        rb.AddForceAtPosition(transform.up * (springForce * rb.mass), topMountWorld, ForceMode.Force);
                    }
                }

                Vector3 wheelHubPos = topMountWorld - transform.up * springLength;
                Quaternion steerRot = Quaternion.AngleAxis(w.currentSteerAngle, transform.up);
                Vector3 wheelForward = Vector3.ProjectOnPlane(steerRot * transform.forward, hit.normal).normalized;
                Vector3 wheelRight = Vector3.ProjectOnPlane(steerRot * transform.right, hit.normal).normalized;

                // 2. LATERAL GRIP
                Vector3 contactVel = rb.GetPointVelocity(hit.point);
                float sidewaysVel = Vector3.Dot(wheelRight, contactVel);

                float powerOversteer = (!w.isFrontWheel && throttleInput > 0.5f) ? Mathf.Abs(steerInput) * 0.25f : 0f;
                float effectiveRearGrip = Mathf.Max(0.05f, rearTireGrip - powerOversteer);
                float grip = w.isFrontWheel ? frontTireGrip : (IsHandbraking ? handbrakeRearGrip : effectiveRearGrip);

                float speedGripBoost = Mathf.Lerp(1.0f, highSpeedFrontGripBoost, speedRatio);
                float lateralForce = -sidewaysVel * grip * speedGripBoost * lateralGripStrength * wheelMassShare;

                // High cap so high-speed turns aren't bottlenecked at 1.2G
                float maxLateralForce = rb.mass * 30f;
                lateralForce = Mathf.Clamp(lateralForce, -maxLateralForce, maxLateralForce);

                Vector3 gripForcePos = hit.point + transform.up * (Vector3.Dot(rb.worldCenterOfMass - hit.point, transform.up) - 0.1f);
                rb.AddForceAtPosition(wheelRight * lateralForce, gripForcePos, ForceMode.Force);

                // 3. LONGITUDINAL DRIVE (RWD) / HAND-BRAKE DRIFT / GRADUAL COAST
                float forwardVel = Vector3.Dot(wheelForward, contactVel);
                float driveForce = 0f;

                if (IsHandbraking && !w.isFrontWheel)
                {
                    float power = (throttleInput > 0.05f && forwardVel < maxSpeed)
                        ? throttleInput * acceleration * driftThrottleKeep * wheelMassShare * 2f
                        : 0f;
                    driveForce = power - (forwardVel * handbrakeForce * wheelMassShare);
                }
                else if (!w.isFrontWheel && throttleInput > 0.05f && forwardVel < maxSpeed)
                {
                    driveForce = throttleInput * acceleration * wheelMassShare * 2f;
                }
                else if (!w.isFrontWheel && throttleInput < -0.05f && forwardVel > -maxReverseSpeed)
                {
                    driveForce = throttleInput * reverseAcceleration * wheelMassShare * 2f;
                }
                else if (Mathf.Abs(throttleInput) <= 0.05f)
                {
                    driveForce = -forwardVel * coastDrag * wheelMassShare;
                }

                rb.AddForceAtPosition(wheelForward * driveForce, wheelHubPos, ForceMode.Force);
            }
            else
            {
                w.isGrounded = false;
                w.currentSpringLength = Mathf.Lerp(w.currentSpringLength, maxSpringLength, 10f * Time.fixedDeltaTime);
            }
        }

        IsGrounded = groundedWheels > 0;

        // 4. REDIRECT FORWARD MOMENTUM INTO HEADING (Kills residual ice-skating when gripping)
        if (IsGrounded && !IsHandbraking && Speed > 2f)
        {
            Vector3 localVel = transform.InverseTransformDirection(rb.velocity);
            float sideKill = Mathf.Lerp(4f, 9f, speedRatio) * Time.fixedDeltaTime;
            localVel.x = Mathf.Lerp(localVel.x, 0f, sideKill);
            rb.velocity = transform.TransformDirection(localVel);
        }

        // 5. DRIFT YAW INITIATION (Kicks the tail out when steering + Space at speed)
        if (IsGrounded && IsHandbraking && Mathf.Abs(steerInput) > 0.05f && Speed > 4f)
        {
            float driftSpeedFactor = Mathf.Clamp01(Speed / 14f);
            float forwardSign = transform.InverseTransformDirection(rb.velocity).z >= -0.1f ? 1f : -1f;
            rb.AddTorque(transform.up * (steerInput * forwardSign * driftYawAssist * driftSpeedFactor * rb.mass), ForceMode.Force);
        }
    }

    private void UpdateWheelVisuals()
    {
        if (rb == null || wheels == null) return;

        float forwardSpeed = transform.InverseTransformDirection(rb.velocity).z;

        for (int i = 0; i < wheels.Length; i++)
        {
            ref WheelVisual w = ref wheels[i];
            if (w.spinMesh == null) continue;

            float yOffset = suspensionRestDist - w.currentSpringLength;
            Vector3 targetLocalPos = w.restLocalPos + new Vector3(0f, yOffset, 0f);

            if (w.steerPivot != null)
            {
                w.steerPivot.localPosition = targetLocalPos;
                if (w.isFrontWheel)
                {
                    w.steerPivot.localRotation = w.restLocalRot * Quaternion.Euler(0f, w.currentSteerAngle, 0f);
                }
            }
            else
            {
                w.spinMesh.localPosition = targetLocalPos;
            }

            float angularVelRad = (forwardSpeed * wheelSpinMultiplier) / Mathf.Max(0.05f, w.radius);
            w.currentSpinAngle = (w.currentSpinAngle + angularVelRad * Mathf.Rad2Deg * Time.deltaTime) % 360f;
            w.spinMesh.localRotation = Quaternion.Euler(w.currentSpinAngle, 0f, 0f);
        }
    }

    private void OnDrawGizmosSelected()
    {
        if (wheels == null) return;

        for (int i = 0; i < wheels.Length; i++)
        {
            Vector3 restLocal = Application.isPlaying
                ? wheels[i].restLocalPos
                : (wheels[i].steerPivot != null ? wheels[i].steerPivot.localPosition : (wheels[i].spinMesh != null ? wheels[i].spinMesh.localPosition : Vector3.zero));

            Vector3 topMount = transform.TransformPoint(restLocal + Vector3.up * suspensionRestDist);
            float maxLen = suspensionRestDist + suspensionTravel + Mathf.Max(0.05f, wheels[i].radius);

            Gizmos.color = Color.green;
            Gizmos.DrawWireSphere(topMount, 0.05f);
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(topMount, topMount - transform.up * maxLen);
        }
    }
}