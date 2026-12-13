using UnityEngine;

public class IsometricCameraFollow : MonoBehaviour
{
    [Header("Target & Framing")]
    [SerializeField] private Transform target;
    [SerializeField] private Vector3 offset = new Vector3(-16f, 14f, -16f);
    [SerializeField] private Vector3 isometricEulerAngles = new Vector3(35.264f, 45f, 0f);
    [SerializeField] private bool lockRotation = true;

    [Header("Follow Delay")]
    [Tooltip("Higher = tighter follow, Lower = more lag/delay")]
    [SerializeField] private float smoothTime = 0.22f;
    [SerializeField] private float maxFollowSpeed = 80f;

    [Header("Optional Speed Lead & Zoom")]
    [SerializeField] private Rigidbody targetRigidbody;
    [SerializeField] private float velocityLeadAmount = 0.12f;
    [SerializeField] private float maxLeadDistance = 4f;
    [SerializeField] private bool dynamicOrthographicSize = false;
    [SerializeField] private float baseOrthoSize = 10f;
    [SerializeField] private float maxSpeedOrthoSize = 13.5f;
    [SerializeField] private float maxSpeedForZoom = 28f;

    private Vector3 currentVelocity;
    private Camera cam;

    private void Awake()
    {
        cam = GetComponent<Camera>();
        if (target != null && targetRigidbody == null)
        {
            targetRigidbody = target.GetComponent<Rigidbody>();
        }
    }

    private void LateUpdate()
    {
        if (target == null) return;

        if (lockRotation)
        {
            transform.rotation = Quaternion.Euler(isometricEulerAngles);
        }

        Vector3 desiredPosition = target.position + offset;

        if (targetRigidbody != null && velocityLeadAmount > 0f)
        {
            Vector3 horizontalVel = new Vector3(targetRigidbody.velocity.x, 0f, targetRigidbody.velocity.z);
            Vector3 lead = Vector3.ClampMagnitude(horizontalVel * velocityLeadAmount, maxLeadDistance);
            desiredPosition += lead;
        }

        transform.position = Vector3.SmoothDamp(
            transform.position,
            desiredPosition,
            ref currentVelocity,
            Mathf.Max(0.01f, smoothTime),
            maxFollowSpeed,
            Time.deltaTime
        );

        if (dynamicOrthographicSize && cam != null && cam.orthographic && targetRigidbody != null)
        {
            float speedRatio = Mathf.Clamp01(targetRigidbody.velocity.magnitude / Mathf.Max(0.1f, maxSpeedForZoom));
            float targetSize = Mathf.Lerp(baseOrthoSize, maxSpeedOrthoSize, speedRatio);
            cam.orthographicSize = Mathf.Lerp(cam.orthographicSize, targetSize, 5f * Time.deltaTime);
        }
    }
}