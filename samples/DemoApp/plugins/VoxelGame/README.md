# VoxelGame

A plugin for a NetVue-style modular app: a C# module (`PluginModule.cs`,
implementing `IAppModule`) paired with a standalone Vue bundle (`client/`).

A Minecraft-style voxel world rendered with [three.js](https://threejs.org/):
rolling procedural hills, shadow-casting directional lighting, low-poly
trees/rocks, wind-swaying grass (animated entirely on the GPU via a custom
vertex shader), a particle system (block-break bursts + ambient fireflies),
first-person WASD movement with mouse-look, jumping/falling physics, and
collision with trees/rocks. Everything is generated at runtime — no textures
or model files shipped. A small hand-rolled Entity-Component-System
(`voxel/ecs.ts`) drives the player and the particles — see "How it's wired
up" below for which parts are ECS-driven and which are deliberately not.

## Expected layout

The host's `PluginLoader` scans `plugins/` for folders shaped like this —
that's the entire contract, no registration file needed:

```
plugins/VoxelGame/
  bin/VoxelGame.dll            <- from `dotnet build` (OutputPath is flattened to bin\)
  client/dist/index.js         <- from `npm run build` in client/
```

## Building

```bash
dotnet build VoxelGame.csproj
```

This also builds `client/` (via an MSBuild target that runs `npm install` /
`npm run build`), so a single `dotnet build` produces both halves. Restart
the host app afterwards to pick it up — it (re)scans `plugins/` on every
startup.

## How it's wired up

- **PluginModule.cs** implements `IAppModule` (from the `NetVue.Core`
  NuGet package) and declares one route, `/voxelgame/play` — descriptive
  metadata included in `manifest.json`, the actual Vue Router registration
  happens in `client/src/index.ts`.
- **client/src/index.ts** registers two things: a landing card
  (`host.registerCard(...)`, `listName: 'landing-cards'`) and the
  `/voxelgame/play` route (`host.addRoute(...)`).
- **client/src/voxel/world.ts** is the engine's orchestrator —
  `createVoxelWorld(container, { interactive })` wires up every module
  below into one scene; `interactive: false` (used by the card) gives a
  slow auto-orbiting camera and no input, `interactive: true` (used by the
  play route) adds a real player. It also owns lighting (a hemisphere fill
  + a shadow-casting directional "sun") and raycasted block break/place.
- **client/src/voxel/ecs.ts** — a small, real Entity-Component-System
  (entities are numeric ids, components are plain data in `Map<entityId,
  data>` stores, a "system" is just a function that queries and mutates).
  Used for the two things in this game with actual per-frame simulation
  state: the player (`player.ts`'s `PlayerController`, physics + collision)
  and particles (`particles.ts`'s `ParticleSystem`, spawn → integrate →
  despawn). Bulk terrain, trees, rocks, and grass are deliberately **not**
  entities — they're static or GPU-driven and never need per-frame CPU
  state, so forcing them through the ECS would just be ceremony.
- **client/src/voxel/terrain.ts** — the heightmap (`heightAt`, a deterministic
  sum-of-sines stand-in for real Perlin/Simplex noise) and the two
  `THREE.InstancedMesh`es that render it (grass-topped columns + the dirt
  underneath), each instance colour-tinted slightly so the field isn't
  perfectly flat and uniform.
- **client/src/voxel/trees.ts** — trees (a tapered cylinder trunk + three
  jittered, low-poly icosahedra per canopy) and rocks (jittered
  dodecahedra), both returning collision circles. Low-poly + randomised
  offsets is deliberate: unlike axis-aligned cubes of identical size (the
  original version), these never produce a coincident flat face even when
  two overlap, which is what was causing the z-fighting/"ghosting" glitch
  on trees. Rejection-sampled spacing on top of that keeps whole trees from
  overlapping at all.
- **client/src/voxel/grass.ts** — wind-swaying grass tufts (two crossed
  planes each, for a full silhouette from any angle), animated entirely on
  the GPU via a custom vertex-shader patch (`onBeforeCompile`, one `uTime`
  uniform + a per-instance `phase` attribute) — zero per-frame CPU cost no
  matter how many blades exist.
- **client/src/voxel/particles.ts** — `ParticleSystem`, a fixed-size pool
  (one `InstancedMesh`) driven by the ECS: breaking a block spawns a
  dirt-coloured burst, each particle a real entity with Position/Velocity/
  Life components. `createFireflies` is the deliberate non-ECS counterpart:
  purely cosmetic, never despawns, so it's plain arrays instead.
- **client/src/voxel/player.ts** — `PlayerController`: `PointerLockControls`
  for mouse-look, WASD, a real jump/fall (gravity-integrated, not snapped),
  capped-speed climbing onto a higher block, and circle-vs-circle collision
  against every tree/rock so you can't walk through one.
- **VoxelGameCard.vue** mounts a small, non-interactive preview into the
  landing-page card; clicking anywhere on the card navigates to
  `/voxelgame/play` — the exact same world, this time full screen.
- **VoxelGamePage.vue** renders via `<Teleport to="body">` with a
  `fixed inset-0` layer, so it covers the host shell's own nav bar/sidebar
  instead of rendering inside `<RouterView>` like a normal page — that's
  what makes it "full screen" rather than just "a bigger card". Clicking the
  viewport requests pointer lock to start playing; the "Exit" button routes
  back to `/`, disposing the world's renderer/geometries in
  `onBeforeUnmount`.
- **client/vite.config.ts** uses `netVuePlugin()` from
  `@GaetanVigner/plugin-sdk/vite-plugin`, which builds this project in library
  mode and marks `vue`/`vue-router` (and `primevue/card`, demo-local)
  external — kept out of this plugin's own bundle so it runs on the host's
  exact same instance instead of a second copy. `three` is deliberately
  **not** external: the host doesn't provide it, so it bundles straight into
  this plugin's own `dist/index.js` like any other regular dependency.
- Vue SFC `<style>` blocks (and any imported CSS) build to a separate
  `client/dist/style.css`. The host detects it and its loader injects a
  `<link>` for it automatically — no action needed here.
- Override `IAppModule.MapApi` for backend endpoints this plugin's client can
  call at `/api/VoxelGame/{subPath}` — not used here, everything about this
  plugin is client-side.

## Finding NetVue.Core: no parameters needed

This project's `.csproj` references `IAppModule`/`ModuleRoute`/etc. via a
normal `<PackageReference Include="NetVue.Core" .../>`, resolved by a
machine-registered local NuGet source (see `packages/dotnet/README.md` in
the NetVueTemplate repo for the one-time setup) — nothing project-local to
keep in sync, and it works regardless of the host app's actual name or
exactly where this plugin sits on disk. The client side works the same way,
resolving `@GaetanVigner/plugin-sdk` through the local npm registry (see
`packages/js/README.md`).

The one thing that does matter: this project must physically live directly
under `plugins/<name>/` for `PluginLoader`'s *runtime* scan to find it — that
requirement is unrelated to package resolution above and nothing can check
it for you at build time. If Visual Studio's Add New Project dialog put it
somewhere else (e.g. next to `NetVueApp.App`), move the folder under
`plugins/` and re-add it to the solution.
