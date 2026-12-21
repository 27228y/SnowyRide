## Snow Drift Prototype

Unity 3D prototype focused on rear-wheel-drive snow drifting, raycast suspension, V8 engine audio, and real-time snow track deformation.

## Demo

![Gameplay demo](media/demo.gif)

## Scripts

- `VehicleController.cs` — 4-wheel raycast spring-damper suspension, downforce, RWD throttle/coast/handbrake logic, drift yaw assist, and wheel pivot/spin updates.
- `TerrainSnowTracks.cs` — Per-wheel `FixedUpdate` capsule raycasting that carves snow heightmaps and blends splatmap layers above `minSnowWeight`, with dirty-rect batching and restore-on-exit.
- `EngineAudio.cs` — 3D looping V8 audio with a simulated 4-speed gearbox, free-revving on low speed/handbrake, and idle pitch lope.

## Controls

- `W` / `Up`: Throttle / Reverse
- `A` / `D` or `Left` / `Right`: Steer
- `Space`: Handbrake

## Setup

1. Put all three scripts on your vehicle (or assign `targetTerrain` and `wheelPoints` on `TerrainSnowTracks`).
2. Assign `WheelVisual` transforms and `groundLayer` on `VehicleController`.
3. Assign a looping V8 `AudioClip` to `EngineAudio` and match `referenceMaxSpeed` to `maxSpeed`.
4. Confirm `snowLayerIndex` and `trackLayerIndex` match the layers on `TerrainData`.

