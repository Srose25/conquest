# Conquest Project Performance Inspection

Date: 2026-11-30
Project: `C:\Users\stock\conquest`

## Executive summary

The source inspection does not support the renderer as the primary cause of the movement-related stutter. The strongest suspects are movement-triggered world streaming and physics-window updates, followed by large-area XP magnet overlap polling and persistent enemy-ship processing. Rendering has some avoidable baseline cost, but the gameplay shaders are small and the CRT pass is disabled by default.

The project builds successfully with `dotnet build conquest.sln --no-restore`, with 0 warnings and 0 errors. No project files were modified during the inspection.

## Highest-priority suspects

### 1. Chunk generation and physics-window updates can hitch when crossing boundaries

Relevant file: `MapGen.cs`

Relevant functions:

- `MapGen._Process()` — lines 108-146
- `ProcessGenerationQueue()` — lines 239-251
- `ProcessEnemyShipSpawnQueue()` — lines 254-267
- `UpdatePhysicsWindow()` — lines 627-658
- `GenerateChunk()` — lines 679-706
- `SpawnEntity()` — lines 805-854
- `IsSpawnPositionFree()` — lines 887-916

The player crossing a chunk boundary can queue new chunks and hostile spawns. Each frame, the generator processes a chunk and may instantiate a full batch of entities. While generation is still queued, `MapGen._Process()` also calls `UpdatePhysicsWindow()` and cleanup routines.

The scene uses viewport-sized chunks and a 5x5 generation window:

- `scenes/game/World.tscn`: `chunk_size = Vector2(1152, 648)`
- `scenes/game/World.tscn`: `generation_radius = 2`
- `scenes/game/World.tscn`: `passive_entities_per_chunk = 5`
- `scenes/game/World.tscn`: `passive_density_multiplier = 1.25`

`GetPassiveCountForChunk()` scales the passive count by chunk area. With the current values, this produces approximately 21 asteroids per chunk, or up to roughly 525 generated asteroid nodes in the 5x5 window.

When the player moves quickly enough to cross multiple chunks, `QueueInitialChunkWindow()` can queue a complete 5x5 window. This makes the visible symptom movement-dependent even though the expensive work is CPU-side scene creation, collision setup, and entity bookkeeping rather than fragment shading.

`SpawnEntity()` performs random spawn probing. `IsSpawnPositionFree()` scans existing container children and, for hostile entities, can also perform `DirectSpaceState.IntersectShape()`. As the generated population grows, this work becomes more expensive.

Recommended evaluation:

1. Add counters for `_pendingChunks`, `_pendingEnemyShipSpawns`, passive entity count, active entity count, and per-frame generation time.
2. Compare frame time while moving within one chunk versus crossing chunk boundaries.
3. Update only entities in chunks entering or leaving the active physics window instead of rescanning every entity after each generated chunk.
4. Consider reducing passive density or representing distant asteroids as non-physics visuals until they enter the immediate physics window.
5. Consider pooling entity scenes instead of repeatedly instantiating and freeing them.

### 2. The active physics population is large

Relevant files:

- `scripts/BreakableEntityController.cs`
- `MapGen.cs`
- `scenes/actors/PassiveEntity.tscn`

Relevant functions/properties:

- `BreakableEntityController._Ready()` — lines 33-59
- `BreakableEntityController._PhysicsProcess()` — lines 82-107
- `BreakableEntityController.SetSimulationEnabled()` — lines 71-80
- `MapGen.UpdatePhysicsWindow()` — lines 627-658

Asteroids are `RigidBody2D` instances with contact monitoring enabled, collision masks covering the player, asteroids, enemies, and bullets, and ten-second push behavior after contact. The immediate 3x3 physics window can contain approximately 189 active asteroids under the current density settings.

This is a plausible source of physics-thread stalls during fast movement or asteroid contact. The player uses `MoveAndSlide()` and then processes all slide collisions in `PlayerController.HandleAsteroidContacts()`.

Recommended evaluation:

- Profile Physics 2D time while pushing through a dense asteroid region.
- Temporarily reduce `passive_density_multiplier` to compare frame time.
- Temporarily disable asteroid-to-asteroid collisions to determine whether contact solving is the dominant cost.
- Keep only the closest region as full `RigidBody2D` simulation; use simpler collision or static visual representations farther away.

### 3. XP magnetism performs broad overlap polling every physics tick

Relevant file: `scripts/PlayerController.cs`

Relevant functions:

- `PlayerController._PhysicsProcess()` — lines 343-373
- `HandleMagnetism()` — lines 458-469
- `AttractDropsInField()` — lines 471-480
- `UpdateXpMagnetCoverage()` — lines 483-493

Every physics frame, the player:

1. Allocates a new `HashSet<IMagnetizableDrop>`.
2. Calls `GetOverlappingAreas()` on the high magnet field.
3. Calls it again on the low magnet field.
4. Calls it again on the large XP-only field.

The XP field is intentionally expanded to cover the camera diagonal, and its radius is reassigned every physics frame. As the smoothed camera moves, the radius changes with the camera offset. With many XP drops on screen, this can create significant overlap-query and allocation cost.

Recommended evaluation and fix:

- Track drops with `AreaEntered`/`AreaExited` sets instead of polling all overlap lists every tick.
- Reuse a collection rather than allocating a `HashSet` every physics frame.
- Only update the XP collision shape when viewport size, zoom, or camera coverage changes materially.
- Record the number of overlapping XP drops and compare it with physics frame time.

### 4. Enemy ships persist outside the active window and still run `_Process()`

Relevant files:

- `scripts/EnemyShipController.cs`
- `MapGen.cs`

Relevant functions:

- `EnemyShipController._Process()` — lines 229-257
- `EnemyShipController.SetWithinPhysicsWindow()` — lines 516-530
- `MapGen.UpdatePhysicsWindow()` — lines 627-658
- `MapGen.RemoveTrackersOutsideActiveRadius()` — lines 612-624

`SetWithinPhysicsWindow(false)` disables enemy-ship physics processing, but it does not disable the normal `_Process()` callback. Off-window ships still perform coasting, player lookup, distance checks, health-bar animation checks, and redraw decisions.

Trackers and asteroids are removed or frozen outside their active radius, but the source comments explicitly state that enemy ships persist. Long-distance traversal can therefore increase the total number of ship callbacks and make later chunk updates more expensive.

Recommended evaluation and fix:

- Add a hard cap or unload policy for distant ships.
- Disable `_Process()` for ships outside the physics/tracking radius unless they are actively coasting or animating.
- Move distant ship coasting to a low-frequency manager update.
- Keep a chunk-indexed ship registry so active-window changes do not require scanning every active entity.

## Secondary CPU and AI scaling risks

### Full-group scans in enemy AI

Relevant file: `scripts/EnemyShipController.cs`

The following behaviors scan entire Godot groups rather than nearby entities:

- `SelectPatrolTarget()` — around lines 843-882 scans all `breakable` nodes.
- `EvadePlayerBullets()` — around lines 1208-1234 scans all `player_bullet` nodes for each ship.
- `TryChooseCoverPosition()` — around lines 1930-1962 scans all asteroids.
- `SignalNearbyAllies()` — around lines 1984-2001 scans all enemy ships.

Some are infrequent, and nearby asteroid sensing is already cached through `RefreshNearbyAsteroidCache()`. However, the worst-case cost scales with both the number of ships and the number of projectiles/asteroids. This should be checked after ship counts are instrumented.

### Projectile and effect allocation

Relevant files:

- `scripts/BulletController.cs`
- `scripts/EnemyBoltController.cs`
- `scripts/BulletImpactController.cs`
- `scripts/EnemyBoltImpactController.cs`
- `scripts/BreakEffectController.cs`
- `scripts/DeathExplosionController.cs`
- `scripts/EnemyShipExplosionController.cs`

Bullets, impact effects, explosions, XP drops, and repair drops are instantiated and freed repeatedly. The volume is probably not the main cause during ordinary movement, but a fast combat sequence can create allocation and garbage-collection spikes. Object pooling is recommended if profiling shows allocation spikes.

## Rendering findings

### Starfield overdraw is a baseline cost, not a movement-specific bottleneck

Relevant file: `scenes/game/World.tscn`

The world contains three `Parallax2D` star layers. The mid and near layers use additive blending, and all layers use repeated textures. This creates full-screen background overdraw, but the textures are small and the shaders are simple. Camera movement changes transforms; it does not make the fragment logic substantially more expensive.

The unused `shaders/StarfieldScroll.gdshader` is not referenced by the gameplay world.

### Per-instance hit-flash materials may reduce batching

Relevant files:

- `scripts/BreakableEntityController.cs`, `_Ready()` around lines 48-54
- `scripts/ActiveEnemyController.cs`, `_Ready()` around lines 52-57
- `scripts/EnemyShipController.cs`, `_Ready()` around lines 210-215
- `shaders/HitFlash.gdshader`

Each entity duplicates its shader material so it can change `flash_amount` independently. This is functionally correct, but hundreds of unique material instances may reduce 2D batching and increase draw-call overhead.

Possible improvements:

- Use sprite modulation for simple hit flashes.
- Assign unique materials only while an entity is actively flashing.
- Use shared materials where per-instance shader parameters are unnecessary.
- Profile 2D draw calls before and after changing this; do not assume it is the dominant issue.

### The CRT shader is conditional

Relevant file: `scenes/game/Game.tscn`

The CRT overlay is present but `visible = false` by default. When enabled, `shaders/CrtFilter.gdshader` performs a screen-texture read over the entire viewport. It can be GPU-expensive on low-end hardware, but it should not affect default gameplay.

### Per-frame custom redraws are unnecessary baseline work

Relevant files:

- `MapGen.cs`, `_Process()` calls `QueueRedraw()` every frame.
- `scripts/HealthBarController.cs`, `_Process()` calls `QueueRedraw()` every frame.
- `scripts/ExperienceBarController.cs`, `_Process()` calls `QueueRedraw()` every frame.

`MapGen._Draw()` rebuilds roughly 112 grid lines each rendered frame. This is not likely to explain a major hitch, but the grid can be redrawn only when the camera crosses a grid-cell boundary. HUD redraws can similarly be event-driven except while an animation is active.

## Perceived lag versus actual frame drops

Relevant file: `scripts/CameraFollowController.cs`

The camera intentionally follows the player with `FollowDelaySeconds = 1.0f / 8.0f` and updates in `_Process()`, while player motion occurs in `_PhysicsProcess()`. At higher player velocity, this creates a larger visible gap between the player and camera center. With `common/physics_interpolation=true` in `project.godot`, the combination should be tested as a possible source of perceived stutter.

Recommended A/B tests:

1. Set `FollowDelaySeconds` temporarily to zero.
2. Test with physics interpolation disabled in a development build.
3. Compare actual frame time and camera/player screen displacement.

If frame time is stable but the visual motion improves, the problem is camera presentation rather than renderer throughput.

## Prioritized action plan

### P0: Measure before changing architecture

Capture separate runs for:

1. Player movement within a single chunk.
2. Crossing one chunk boundary.
3. Crossing multiple chunk boundaries at high speed.
4. High XP-drop density.
5. Dense asteroid contact.
6. CRT enabled versus disabled.

Record:

- total frame time
- script time
- Physics 2D time
- rendering time
- 2D draw calls
- visible instance count
- asteroid count
- active rigid-body count
- enemy ship count
- XP overlap count
- pending generation queue lengths

### P1: Address likely movement hitches

- Make chunk streaming incremental by chunk/entity budget rather than by whole-chunk batches.
- Update physics-window state by chunk deltas instead of rescanning all entities.
- Reduce active rigid-body density.
- Replace XP magnet polling with maintained overlap sets.
- Cap or unload persistent enemy ships.

### P2: Reduce baseline rendering and allocation cost

- Remove unnecessary per-frame redraws.
- Reduce unique hit-flash material instances.
- Pool bullets, pickups, and short-lived impact effects.
- Evaluate starfield layer count and CRT cost on target hardware.

## Final assessment

The most credible root cause is a CPU/physics hitch at chunk transitions, amplified by a large active asteroid population. The XP magnet system and persistent enemy-ship callbacks are additional movement-sensitive scaling problems. The renderer has optimization opportunities, but the current shader code does not appear bloated enough to be the primary explanation without profiler evidence.
