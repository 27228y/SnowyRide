# Snow Drift Prototype

![Unity](https://img.shields.io/badge/Engine-Unity_3D-000000?style=flat-square&logo=unity) ![RWD](https://img.shields.io/badge/Drive-RWD_Drift-3B82F6?style=flat-square) ![Audio](https://img.shields.io/badge/Audio-3D_V8-EF4444?style=flat-square)

RWD snow drifting prototype built in Unity with raycast suspension, procedural V8 audio, and real-time terrain deformation.

![Gameplay demo](media/demo.gif)

---

### Core Systems

| Script | What it does |
| :--- | :--- |
| **`VehicleController.cs`** | 4-wheel raycast suspension, downforce, RWD drift physics, yaw assist, wheel animation. |
| **`TerrainSnowTracks.cs`** | Per-wheel heightmap carving & splatmap blending with dirty-rect batching and restore-on-exit. |
| **`EngineAudio.cs`** | Looping 3D V8 audio, simulated 4-speed gearbox, free-revving, and idle pitch lope. |

---

### Controls

* **`W` / `Up`** — Throttle / Reverse
* **`A` / `D`** or **`Left` / `Right`** — Steer
* **`Space`** — Handbrake

---

### Quick Setup

1. Attach all three scripts to your vehicle (assign `targetTerrain` and `wheelPoints` on `TerrainSnowTracks`).
2. Hook up `WheelVisual` transforms and `groundLayer` on `VehicleController`.
3. Drop in a looping V8 `AudioClip` on `EngineAudio` and match `referenceMaxSpeed` to `maxSpeed`.
4. Verify `snowLayerIndex` and `trackLayerIndex` match your `TerrainData` layers.
