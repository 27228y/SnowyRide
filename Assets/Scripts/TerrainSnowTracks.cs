using UnityEngine;

public class TerrainSnowTracks : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Terrain targetTerrain;
    [Tooltip("Assign your 4 wheel pivots or contact transforms.")]
    [SerializeField] private Transform[] wheelPoints;
    [SerializeField] private LayerMask groundLayer = ~0;

    [Header("Surface Filtering (Splatmap Layers)")]
    [Tooltip("Terrain Layer index of your fresh snow texture (usually 0).")]
    [SerializeField] private int snowLayerIndex = 0;
    [Tooltip("Terrain Layer index for packed/compressed snow tracks (usually 1).")]
    [SerializeField] private int trackLayerIndex = 1;
    [Range(0.05f, 1f)]
    [Tooltip("Minimum snow weight required on the terrain to leave a track (ignores asphalt/dirt below this).")]
    [SerializeField] private float minSnowWeight = 0.5f;

    [Header("Track Dimensions")]
    [Tooltip("How deep the tire sinks into the snow (in meters).")]
    [SerializeField] private float trackDepth = 0.06f;
    [Tooltip("Radius (half-width) of the tire rut in meters.")]
    [SerializeField] private float trackRadius = 0.25f;
    [Tooltip("Minimum distance a wheel must travel before extending the track segment.")]
    [SerializeField] private float minStampDistance = 0.06f;
    [Tooltip("Max gap allowed to connect two points (prevents bridging across jumps).")]
    [SerializeField] private float maxConnectDistance = 2.0f;
    [Tooltip("Raycast distance from wheel pivot down to terrain.")]
    [SerializeField] private float groundCheckDistance = 0.65f;

    [Header("Texture Painting")]
    [SerializeField] private bool paintTrackTexture = true;
    [Range(0f, 1f)]
    [SerializeField] private float trackPaintStrength = 0.85f;

    private TerrainData terrainData;
    private Collider terrainCollider;
    private Vector3 terrainPos;
    private Vector3 invTerrainSize;
    private int heightmapRes;
    private int alphamapRes;
    private int numTerrainLayers;
    private float normalizedDepth;
    private float minStampDistSq;
    private float maxConnectDistSq;

    // Cached full-terrain backups
    private float[,] originalHeights;
    private float[,] currentHeights;
    private float[,,] originalAlphamaps;
    private float[,,] currentAlphamaps;

    // Pre-allocated reusable patch buffer
    private float[,] heightPatchBuffer;
    private int maxHeightPatchDim;

    // Per-frame batched dirty rectangles
    private bool frameHeightDirty;
    private int frameMinHX, frameMaxHX, frameMinHZ, frameMaxHZ;

    private bool frameAlphaDirty;
    private int frameMinAX, frameMaxAX, frameMinAZ, frameMaxAZ;

    // Session-wide dirty bounds for fast restoration on exit
    private bool sessionHeightDirty;
    private int sessionMinHX, sessionMaxHX, sessionMinHZ, sessionMaxHZ;

    private bool sessionAlphaDirty;
    private int sessionMinAX, sessionMaxAX, sessionMinAZ, sessionMaxAZ;

    // Per-wheel previous hit point for continuous segment stamping
    private Vector3[] lastHitPos;
    private bool[] hasLastHit;

    private int radiusSamplesHX, radiusSamplesHZ;
    private int radiusSamplesAX, radiusSamplesAZ;
    private float heightToAlphaScaleX, heightToAlphaScaleZ;
    private float trackRadiusSq;
    private float invTrackRadiusSq;
    private float heightCellSizeX, heightCellSizeZ;
    private float alphaCellSizeX, alphaCellSizeZ;

    private void Start()
    {
        if (targetTerrain == null)
        {
            targetTerrain = Terrain.activeTerrain;
        }

        if (targetTerrain == null || wheelPoints == null || wheelPoints.Length == 0)
        {
            enabled = false;
            return;
        }

        terrainData = targetTerrain.terrainData;
        terrainCollider = targetTerrain.GetComponent<Collider>();
        terrainPos = targetTerrain.transform.position;

        Vector3 size = terrainData.size;
        invTerrainSize = new Vector3(1f / size.x, 1f / size.y, 1f / size.z);
        normalizedDepth = trackDepth * invTerrainSize.y;
        minStampDistSq = minStampDistance * minStampDistance;
        maxConnectDistSq = maxConnectDistance * maxConnectDistance;

        trackRadiusSq = trackRadius * trackRadius;
        invTrackRadiusSq = 1f / Mathf.Max(0.0001f, trackRadiusSq);

        heightmapRes = terrainData.heightmapResolution;
        alphamapRes = terrainData.alphamapResolution;
        numTerrainLayers = terrainData.alphamapLayers;

        if (numTerrainLayers <= snowLayerIndex || numTerrainLayers <= trackLayerIndex || snowLayerIndex == trackLayerIndex)
        {
            Debug.LogWarning($"[TerrainSnowTracks] Invalid Snow ({snowLayerIndex}) or Track ({trackLayerIndex}) layer indices.", this);
            enabled = false;
            return;
        }

        heightCellSizeX = size.x / (heightmapRes - 1);
        heightCellSizeZ = size.z / (heightmapRes - 1);
        alphaCellSizeX = size.x / (alphamapRes - 1);
        alphaCellSizeZ = size.z / (alphamapRes - 1);

        heightToAlphaScaleX = (float)(alphamapRes - 1) / Mathf.Max(1, heightmapRes - 1);
        heightToAlphaScaleZ = (float)(alphamapRes - 1) / Mathf.Max(1, heightmapRes - 1);

        radiusSamplesHX = Mathf.Max(1, Mathf.CeilToInt(trackRadius / heightCellSizeX));
        radiusSamplesHZ = Mathf.Max(1, Mathf.CeilToInt(trackRadius / heightCellSizeZ));

        radiusSamplesAX = Mathf.Max(1, Mathf.CeilToInt(trackRadius / alphaCellSizeX));
        radiusSamplesAZ = Mathf.Max(1, Mathf.CeilToInt(trackRadius / alphaCellSizeZ));

        originalHeights = terrainData.GetHeights(0, 0, heightmapRes, heightmapRes);
        currentHeights = (float[,])originalHeights.Clone();

        originalAlphamaps = terrainData.GetAlphamaps(0, 0, alphamapRes, alphamapRes);
        currentAlphamaps = (float[,,])originalAlphamaps.Clone();

        maxHeightPatchDim = Mathf.Min(heightmapRes, (radiusSamplesHX + radiusSamplesHZ) * 6 + 64);
        heightPatchBuffer = new float[maxHeightPatchDim, maxHeightPatchDim];

        lastHitPos = new Vector3[wheelPoints.Length];
        hasLastHit = new bool[wheelPoints.Length];
    }

    private void FixedUpdate()
    {
        Vector3 downDir = -transform.up;
        Vector3 upOffset = transform.up * 0.2f;
        float rayLen = groundCheckDistance + 0.2f;

        for (int i = 0; i < wheelPoints.Length; i++)
        {
            Transform wheel = wheelPoints[i];
            if (wheel == null) continue;

            if (Physics.Raycast(wheel.position + upOffset, downDir, out RaycastHit hit, rayLen, groundLayer, QueryTriggerInteraction.Ignore)
                && hit.collider == terrainCollider)
            {
                Vector3 currentHit = hit.point;

                if (!hasLastHit[i])
                {
                    StampSegmentInMemory(currentHit, currentHit);
                    lastHitPos[i] = currentHit;
                    hasLastHit[i] = true;
                }
                else
                {
                    float distSq = (currentHit - lastHitPos[i]).sqrMagnitude;
                    if (distSq >= minStampDistSq)
                    {
                        if (distSq <= maxConnectDistSq)
                        {
                            StampSegmentInMemory(lastHitPos[i], currentHit);
                        }
                        else
                        {
                            StampSegmentInMemory(currentHit, currentHit);
                        }
                        lastHitPos[i] = currentHit;
                    }
                }
            }
            else
            {
                // Wheel lifted off terrain; break line continuity until it lands again
                hasLastHit[i] = false;
            }
        }
    }

    private void StampSegmentInMemory(Vector3 worldA, Vector3 worldB)
    {
        // Convert segment endpoints to terrain-local XZ space (in meters)
        float ax = worldA.x - terrainPos.x;
        float az = worldA.z - terrainPos.z;
        float bx = worldB.x - terrainPos.x;
        float bz = worldB.z - terrainPos.z;

        float abx = bx - ax;
        float abz = bz - az;
        float abLenSq = abx * abx + abz * abz;
        float invAbLenSq = abLenSq > 0.000001f ? 1f / abLenSq : 0f;

        // World-space bounding box of capsule (segment + trackRadius padding)
        float minWorldX = Mathf.Min(ax, bx) - trackRadius;
        float maxWorldX = Mathf.Max(ax, bx) + trackRadius;
        float minWorldZ = Mathf.Min(az, bz) - trackRadius;
        float maxWorldZ = Mathf.Max(az, bz) + trackRadius;

        // 1. UPDATE HEIGHTMAP CAPSULE
        int startHX = Mathf.Clamp(Mathf.FloorToInt(minWorldX / heightCellSizeX), 0, heightmapRes - 1);
        int endHX = Mathf.Clamp(Mathf.CeilToInt(maxWorldX / heightCellSizeX), 0, heightmapRes - 1);
        int startHZ = Mathf.Clamp(Mathf.FloorToInt(minWorldZ / heightCellSizeZ), 0, heightmapRes - 1);
        int endHZ = Mathf.Clamp(Mathf.CeilToInt(maxWorldZ / heightCellSizeZ), 0, heightmapRes - 1);

        bool modifiedH = false;
        for (int hz = startHZ; hz <= endHZ; hz++)
        {
            float pz = hz * heightCellSizeZ;
            int sampleAZ = Mathf.Clamp(Mathf.RoundToInt(hz * heightToAlphaScaleZ), 0, alphamapRes - 1);

            for (int hx = startHX; hx <= endHX; hx++)
            {
                float px = hx * heightCellSizeX;

                // Closest point on segment AB in meters
                float t = invAbLenSq > 0f ? Mathf.Clamp01(((px - ax) * abx + (pz - az) * abz) * invAbLenSq) : 0f;
                float cx = ax + abx * t;
                float cz = az + abz * t;

                float dx = px - cx;
                float dz = pz - cz;
                float distSq = dx * dx + dz * dz;

                if (distSq <= trackRadiusSq)
                {
                    int sampleAX = Mathf.Clamp(Mathf.RoundToInt(hx * heightToAlphaScaleX), 0, alphamapRes - 1);
                    float snowWeight = originalAlphamaps[sampleAZ, sampleAX, snowLayerIndex];
                    if (snowWeight < minSnowWeight) continue;

                    float normDistSq = distSq * invTrackRadiusSq;
                    float falloff = (1f - normDistSq) * snowWeight;
                    float targetH = originalHeights[hz, hx] - normalizedDepth * falloff;
                    if (targetH < 0f) targetH = 0f;

                    if (targetH + 0.00001f < currentHeights[hz, hx])
                    {
                        currentHeights[hz, hx] = targetH;
                        modifiedH = true;
                    }
                }
            }
        }

        if (modifiedH)
        {
            ExpandBounds(ref frameHeightDirty, ref frameMinHX, ref frameMaxHX, ref frameMinHZ, ref frameMaxHZ, startHX, endHX, startHZ, endHZ);
            ExpandBounds(ref sessionHeightDirty, ref sessionMinHX, ref sessionMaxHX, ref sessionMinHZ, ref sessionMaxHZ, startHX, endHX, startHZ, endHZ);
        }

        // 2. UPDATE SPLATMAP CAPSULE
        if (paintTrackTexture)
        {
            int startAX = Mathf.Clamp(Mathf.FloorToInt(minWorldX / alphaCellSizeX), 0, alphamapRes - 1);
            int endAX = Mathf.Clamp(Mathf.CeilToInt(maxWorldX / alphaCellSizeX), 0, alphamapRes - 1);
            int startAZ = Mathf.Clamp(Mathf.FloorToInt(minWorldZ / alphaCellSizeZ), 0, alphamapRes - 1);
            int endAZ = Mathf.Clamp(Mathf.CeilToInt(maxWorldZ / alphaCellSizeZ), 0, alphamapRes - 1);

            bool modifiedA = false;
            for (int azIdx = startAZ; azIdx <= endAZ; azIdx++)
            {
                float pz = azIdx * alphaCellSizeZ;

                for (int axIdx = startAX; axIdx <= endAX; axIdx++)
                {
                    float px = axIdx * alphaCellSizeX;

                    float t = invAbLenSq > 0f ? Mathf.Clamp01(((px - ax) * abx + (pz - az) * abz) * invAbLenSq) : 0f;
                    float cx = ax + abx * t;
                    float cz = az + abz * t;

                    float dx = px - cx;
                    float dz = pz - cz;
                    float distSq = dx * dx + dz * dz;

                    if (distSq <= trackRadiusSq)
                    {
                        float snowWeight = originalAlphamaps[azIdx, axIdx, snowLayerIndex];
                        if (snowWeight < minSnowWeight) continue;

                        float normDistSq = distSq * invTrackRadiusSq;
                        float blend = (1f - normDistSq) * trackPaintStrength * snowWeight;
                        float currentTrackWeight = currentAlphamaps[azIdx, axIdx, trackLayerIndex];

                        if (blend > currentTrackWeight + 0.01f)
                        {
                            float invRemaining = (1f - blend) / Mathf.Max(0.0001f, 1f - currentTrackWeight);
                            for (int layer = 0; layer < numTerrainLayers; layer++)
                            {
                                currentAlphamaps[azIdx, axIdx, layer] = (layer == trackLayerIndex)
                                    ? blend
                                    : currentAlphamaps[azIdx, axIdx, layer] * invRemaining;
                            }
                            modifiedA = true;
                        }
                    }
                }
            }

            if (modifiedA)
            {
                ExpandBounds(ref frameAlphaDirty, ref frameMinAX, ref frameMaxAX, ref frameMinAZ, ref frameMaxAZ, startAX, endAX, startAZ, endAZ);
                ExpandBounds(ref sessionAlphaDirty, ref sessionMinAX, ref sessionMaxAX, ref sessionMinAZ, ref sessionMaxAZ, startAX, endAX, startAZ, endAZ);
            }
        }
    }

    private void LateUpdate()
    {
        if (frameHeightDirty)
        {
            int width = frameMaxHX - frameMinHX + 1;
            int height = frameMaxHZ - frameMinHZ + 1;

            if (width <= maxHeightPatchDim && height <= maxHeightPatchDim)
            {
                for (int z = 0; z < height; z++)
                {
                    int srcZ = frameMinHZ + z;
                    for (int x = 0; x < width; x++)
                    {
                        heightPatchBuffer[z, x] = currentHeights[srcZ, frameMinHX + x];
                    }
                }
                terrainData.SetHeightsDelayLOD(frameMinHX, frameMinHZ, CopySubHeightBuffer(height, width));
            }
            else
            {
                float[,] fallback = new float[height, width];
                for (int z = 0; z < height; z++)
                {
                    int srcZ = frameMinHZ + z;
                    for (int x = 0; x < width; x++)
                    {
                        fallback[z, x] = currentHeights[srcZ, frameMinHX + x];
                    }
                }
                terrainData.SetHeightsDelayLOD(frameMinHX, frameMinHZ, fallback);
            }

            terrainData.SyncHeightmap();
            frameHeightDirty = false;
        }

        if (frameAlphaDirty)
        {
            int width = frameMaxAX - frameMinAX + 1;
            int height = frameMaxAZ - frameMinAZ + 1;

            float[,,] patch = new float[height, width, numTerrainLayers];
            for (int z = 0; z < height; z++)
            {
                int srcZ = frameMinAZ + z;
                for (int x = 0; x < width; x++)
                {
                    int srcX = frameMinAX + x;
                    for (int l = 0; l < numTerrainLayers; l++)
                    {
                        patch[z, x, l] = currentAlphamaps[srcZ, srcX, l];
                    }
                }
            }

            terrainData.SetAlphamaps(frameMinAX, frameMinAZ, patch);
            frameAlphaDirty = false;
        }
    }

    private float[,] CopySubHeightBuffer(int height, int width)
    {
        if (height == maxHeightPatchDim && width == maxHeightPatchDim)
        {
            return heightPatchBuffer;
        }

        float[,] exact = new float[height, width];
        for (int z = 0; z < height; z++)
        {
            for (int x = 0; x < width; x++)
            {
                exact[z, x] = heightPatchBuffer[z, x];
            }
        }
        return exact;
    }

    private static void ExpandBounds(ref bool isDirty, ref int minX, ref int maxX, ref int minZ, ref int maxZ, int sX, int eX, int sZ, int eZ)
    {
        if (!isDirty)
        {
            isDirty = true;
            minX = sX;
            maxX = eX;
            minZ = sZ;
            maxZ = eZ;
        }
        else
        {
            if (sX < minX) minX = sX;
            if (eX > maxX) maxX = eX;
            if (sZ < minZ) minZ = sZ;
            if (eZ > maxZ) maxZ = eZ;
        }
    }

    private void OnApplicationQuit()
    {
        RestoreTerrain();
    }

    private void OnDestroy()
    {
        RestoreTerrain();
    }

    private void RestoreTerrain()
    {
        if (terrainData == null) return;

        if (sessionHeightDirty && originalHeights != null)
        {
            int width = sessionMaxHX - sessionMinHX + 1;
            int height = sessionMaxHZ - sessionMinHZ + 1;
            float[,] restoreH = new float[height, width];

            for (int z = 0; z < height; z++)
            {
                int srcZ = sessionMinHZ + z;
                for (int x = 0; x < width; x++)
                {
                    restoreH[z, x] = originalHeights[srcZ, sessionMinHX + x];
                }
            }

            terrainData.SetHeights(sessionMinHX, sessionMinHZ, restoreH);
            sessionHeightDirty = false;
        }

        if (sessionAlphaDirty && originalAlphamaps != null)
        {
            int width = sessionMaxAX - sessionMinAX + 1;
            int height = sessionMaxAZ - sessionMinAZ + 1;
            float[,,] restoreA = new float[height, width, numTerrainLayers];

            for (int z = 0; z < height; z++)
            {
                int srcZ = sessionMinAZ + z;
                for (int x = 0; x < width; x++)
                {
                    int srcX = sessionMinAX + x;
                    for (int l = 0; l < numTerrainLayers; l++)
                    {
                        restoreA[z, x, l] = originalAlphamaps[srcZ, srcX, l];
                    }
                }
            }

            terrainData.SetAlphamaps(sessionMinAX, sessionMinAZ, restoreA);
            sessionAlphaDirty = false;
        }
    }
}