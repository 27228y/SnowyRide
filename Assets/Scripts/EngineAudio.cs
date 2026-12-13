using UnityEngine;

[RequireComponent(typeof(VehicleController))]
[RequireComponent(typeof(AudioSource))]
public class EngineAudio : MonoBehaviour
{
    [Header("Engine Clip")]
    [Tooltip("Seamless looping V8 engine sound (.wav or .ogg works best for clean loops).")]
    [SerializeField] private AudioClip engineLoopClip;

    [Header("Pitch & Volume")]
    [SerializeField] private float minPitch = 0.55f;
    [SerializeField] private float maxPitch = 1.95f;
    [Range(0f, 1f)]
    [SerializeField] private float idleVolume = 0.35f;
    [Range(0f, 1f)]
    [SerializeField] private float maxVolume = 0.9f;

    [Header("1970s V8 Rev Behavior")]
    [Tooltip("Match this to Max Speed on your VehicleController.")]
    [SerializeField] private float referenceMaxSpeed = 35f;
    [Tooltip("How fast RPM climbs when hitting W.")]
    [SerializeField] private float revUpSpeed = 5.5f;
    [Tooltip("How slowly RPM drops when releasing W (heavy V8 flywheel).")]
    [SerializeField] private float revDownSpeed = 2.6f;
    [Tooltip("Subtle pitch wobble at idle for a cammy muscle car rumble.")]
    [SerializeField] private float idleRumbleAmount = 0.018f;

    [Header("Simulated 4-Speed Gearbox")]
    [SerializeField] private float[] gearMaxSpeedRatios = new float[] { 0.28f, 0.54f, 0.80f, 1.0f };

    private VehicleController vehicle;
    private AudioSource audioSource;
    private float currentRpm;
    private int currentGear;

    private void Awake()
    {
        vehicle = GetComponent<VehicleController>();
        audioSource = GetComponent<AudioSource>();

        audioSource.loop = true;
        audioSource.playOnAwake = true;
        audioSource.spatialBlend = 1f; // 3D sound

        if (engineLoopClip != null)
        {
            audioSource.clip = engineLoopClip;
        }
    }

    private void Start()
    {
        if (audioSource.clip != null && !audioSource.isPlaying)
        {
            audioSource.Play();
        }
    }

    private void Update()
    {
        if (audioSource.clip == null) return;

        float throttle = Mathf.Clamp01(Input.GetAxisRaw("Vertical"));
        float speedRatio = Mathf.Clamp01(vehicle.Speed / Mathf.Max(1f, referenceMaxSpeed));

        UpdateGear(speedRatio);

        float targetRpm;

        // Free-rev when nearly stopped or kicking out a handbrake drift
        if (vehicle.Speed < 1.5f || vehicle.IsHandbraking)
        {
            targetRpm = throttle > 0.05f ? throttle : 0f;
        }
        else
        {
            float gearFloor = currentGear == 0 ? 0f : gearMaxSpeedRatios[currentGear - 1] * 0.65f;
            float gearTop = gearMaxSpeedRatios[currentGear];
            float gearRpm = Mathf.InverseLerp(gearFloor, gearTop, speedRatio);

            // Pressing W surges RPM ahead of wheel speed (torque converter / wheelspin feel)
            float throttleLoad = throttle > 0.05f ? throttle * 0.25f : 0f;
            targetRpm = Mathf.Clamp01(gearRpm + throttleLoad);
        }

        float smoothRate = targetRpm > currentRpm ? revUpSpeed : revDownSpeed;
        currentRpm = Mathf.MoveTowards(currentRpm, targetRpm, smoothRate * Time.deltaTime);

        // Subtle V8 cam lope when sitting at low idle
        float idleLope = currentRpm < 0.12f ? Mathf.Sin(Time.time * 26f) * idleRumbleAmount : 0f;

        audioSource.pitch = Mathf.Lerp(minPitch, maxPitch, currentRpm) + idleLope;

        float targetVol = Mathf.Lerp(idleVolume, maxVolume, Mathf.Max(currentRpm, throttle * 0.85f));
        audioSource.volume = Mathf.Lerp(audioSource.volume, targetVol, 10f * Time.deltaTime);
    }

    private void UpdateGear(float speedRatio)
    {
        if (gearMaxSpeedRatios == null || gearMaxSpeedRatios.Length == 0) return;

        if (currentGear < gearMaxSpeedRatios.Length - 1 && speedRatio > gearMaxSpeedRatios[currentGear])
        {
            currentGear++;
        }
        else if (currentGear > 0 && speedRatio < gearMaxSpeedRatios[currentGear - 1] * 0.82f)
        {
            currentGear--;
        }
    }
}