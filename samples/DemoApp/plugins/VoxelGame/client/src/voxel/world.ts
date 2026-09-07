import * as THREE from 'three'
import { World } from './ecs'
import { WORLD_HALF, heightAt, generateTerrain } from './terrain'
import { generateTrees, generateRocks, type Collider } from './trees'
import { createGrassField } from './grass'
import { ParticleSystem, createFireflies } from './particles'
import { PlayerController } from './player'
import { mulberry32 } from './random'

// The voxel world's engine, orchestrating a handful of independent modules
// (terrain.ts, trees.ts, grass.ts, particles.ts, player.ts, ecs.ts) shared by
// both the landing card (a static, non-interactive preview) and the
// full-screen play route (the real, walkable game) — see
// VoxelGameCard.vue / VoxelGamePage.vue. Everything here is procedural: no
// textures, no external assets, just materials/geometry and a couple of
// small shaders, so the plugin ships with nothing to fetch beyond `three`.

export interface VoxelWorldOptions {
  /** false: slow auto-orbiting camera, no input, no HUD (the card preview).
   *  true: first-person WASD + mouse-look, jump, collisions, block break/place (the real game). */
  interactive: boolean
}

export interface VoxelWorldHandle {
  /** Interactive mode only: request pointer lock to actually start playing. */
  requestPlay(): void
  /** True once pointer lock is active (interactive mode only). */
  isPlaying(): boolean
  /** Stops the render loop and frees all GPU resources — call from onBeforeUnmount. */
  dispose(): void
}

export function createVoxelWorld(container: HTMLElement, options: VoxelWorldOptions): VoxelWorldHandle {
  const { interactive } = options
  const rand = mulberry32(1337) // fixed seed: every mount of this world (card preview, real game) looks like "the same place"
  const world = new World()

  const scene = new THREE.Scene()
  scene.background = new THREE.Color(0x8fc6ec)
  scene.fog = new THREE.Fog(0x8fc6ec, WORLD_HALF * 1.1, WORLD_HALF * 2.6)

  const camera = new THREE.PerspectiveCamera(70, 1, 0.1, 200)

  const renderer = new THREE.WebGLRenderer({ antialias: true })
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2))
  renderer.shadowMap.enabled = true
  renderer.shadowMap.type = THREE.PCFSoftShadowMap
  container.appendChild(renderer.domElement)

  // --- Lighting ---------------------------------------------------------
  // A soft sky/ground ambient fill (hemi) plus a real shadow-casting "sun"
  // (a directional light with its own shadow camera sized to the world) —
  // that combination is what gives the hills/trees actual contact shadows
  // and shading instead of the flat, uniformly-lit look the first version had.
  const hemi = new THREE.HemisphereLight(0xbfd9ff, 0x4a3b2a, 0.9)
  scene.add(hemi)
  const sun = new THREE.DirectionalLight(0xfff4e0, 1.6)
  sun.position.set(WORLD_HALF * 0.5, WORLD_HALF * 1.4, WORLD_HALF * 0.3)
  sun.castShadow = true
  sun.shadow.mapSize.set(2048, 2048)
  const shadowSpan = WORLD_HALF * 1.3
  sun.shadow.camera.left = -shadowSpan
  sun.shadow.camera.right = shadowSpan
  sun.shadow.camera.top = shadowSpan
  sun.shadow.camera.bottom = -shadowSpan
  sun.shadow.camera.near = 1
  sun.shadow.camera.far = WORLD_HALF * 4
  sun.shadow.bias = -0.0015
  scene.add(sun, sun.target)

  // --- World content ------------------------------------------------------
  const terrain = generateTerrain(rand)
  scene.add(terrain.topMesh, terrain.fillMesh)

  const trees = generateTrees(rand, WORLD_HALF)
  for (const mesh of trees.meshes) scene.add(mesh)
  const rocks = generateRocks(rand, WORLD_HALF)
  for (const mesh of rocks.meshes) scene.add(mesh)
  const colliders: Collider[] = [...trees.colliders, ...rocks.colliders]

  const grass = createGrassField(rand, WORLD_HALF, colliders)
  scene.add(grass.mesh)

  const particles = new ParticleSystem(world, 300)
  scene.add(particles.mesh)
  const fireflies = createFireflies(WORLD_HALF, 24)
  scene.add(fireflies.mesh)

  // --- Resize handling ----------------------------------------------------
  function resize(): void {
    const w = container.clientWidth || 1
    const h = container.clientHeight || 1
    camera.aspect = w / h
    camera.updateProjectionMatrix()
    renderer.setSize(w, h)
  }
  resize()
  const resizeObserver = new ResizeObserver(resize)
  resizeObserver.observe(container)

  // --- Player / block break-place ------------------------------------
  let player: PlayerController | null = null
  const disposers: Array<() => void> = []
  const rayHelperMatrix = new THREE.Matrix4()
  const raycaster = new THREE.Raycaster()
  raycaster.far = 8

  if (interactive) {
    player = new PlayerController(world, camera, renderer.domElement, colliders, WORLD_HALF)
    const obj = player.controls.getObject()
    obj.position.set(0.5, heightAt(0, 0) + 1.7, 5.5)
    scene.add(obj)

    function removeTopInstance(index: number): void {
      const last = terrain.topPositions.length - 1
      if (index !== last) {
        terrain.topMesh.getMatrixAt(last, rayHelperMatrix)
        terrain.topMesh.setMatrixAt(index, rayHelperMatrix)
        terrain.topPositions[index] = terrain.topPositions[last]
      }
      terrain.topPositions.pop()
      terrain.topMesh.count = terrain.topPositions.length
      terrain.topMesh.instanceMatrix.needsUpdate = true
    }

    function addTopInstance(position: THREE.Vector3): void {
      if (terrain.topPositions.length >= terrain.topMesh.instanceMatrix.count) return // capacity guard
      const idx = terrain.topPositions.length
      rayHelperMatrix.setPosition(position)
      terrain.topMesh.setMatrixAt(idx, rayHelperMatrix)
      terrain.topPositions.push(position.clone())
      terrain.topMesh.count = terrain.topPositions.length
      terrain.topMesh.instanceMatrix.needsUpdate = true
    }

    const onMouseDown = (e: MouseEvent) => {
      if (!player?.controls.isLocked) return
      raycaster.setFromCamera(new THREE.Vector2(0, 0), camera)
      const hit = raycaster.intersectObject(terrain.topMesh)[0]
      if (!hit || hit.instanceId === undefined) return

      if (e.button === 0) {
        // Left click: break the block the crosshair is on, and kick off a
        // little burst of dirt-coloured particles from the same spot.
        particles.spawnBurst(terrain.topPositions[hit.instanceId], 0x8a6a3f, 8)
        removeTopInstance(hit.instanceId)
      } else if (e.button === 2 && hit.face) {
        // Right click: place a new block against the hit face.
        const target = terrain.topPositions[hit.instanceId].clone().add(hit.face.normal)
        addTopInstance(target)
      }
    }
    renderer.domElement.addEventListener('mousedown', onMouseDown)
    renderer.domElement.addEventListener('contextmenu', (e) => e.preventDefault())

    disposers.push(() => renderer.domElement.removeEventListener('mousedown', onMouseDown))
  }

  // --- Render loop ---------------------------------------------------
  let raf = 0
  let last = performance.now()
  let elapsed = 0
  let orbitAngle = 0

  function tick(now: number): void {
    const dt = Math.min((now - last) / 1000, 0.1)
    last = now
    elapsed += dt

    grass.update(elapsed)
    fireflies.update(elapsed, dt)
    particles.update(dt)

    if (interactive && player) {
      player.update(dt)
    } else {
      // Non-interactive preview: slow orbit around the middle of the world.
      orbitAngle += dt * 0.15
      const radius = WORLD_HALF * 1.4
      camera.position.set(Math.sin(orbitAngle) * radius, WORLD_HALF * 0.9, Math.cos(orbitAngle) * radius)
      camera.lookAt(0, WORLD_HALF * 0.25, 0)
    }

    renderer.render(scene, camera)
    raf = requestAnimationFrame(tick)
  }
  raf = requestAnimationFrame(tick)

  return {
    requestPlay(): void {
      player?.controls.lock()
    },
    isPlaying(): boolean {
      return player?.controls.isLocked ?? false
    },
    dispose(): void {
      cancelAnimationFrame(raf)
      resizeObserver.disconnect()
      for (const cleanup of disposers) cleanup()
      player?.dispose()

      terrain.geometry.dispose()
      terrain.materials.forEach((mat) => mat.dispose())
      for (const mesh of [...trees.meshes, ...rocks.meshes]) {
        if (mesh instanceof THREE.InstancedMesh) {
          mesh.geometry.dispose()
          ;(Array.isArray(mesh.material) ? mesh.material : [mesh.material]).forEach((mat) => mat.dispose())
        }
      }
      grass.mesh.geometry.dispose()
      ;(grass.mesh.material as THREE.Material).dispose()
      particles.mesh.geometry.dispose()
      ;(particles.mesh.material as THREE.Material).dispose()
      fireflies.mesh.geometry.dispose()
      ;(fireflies.mesh.material as THREE.Material).dispose()

      renderer.dispose()
      if (renderer.domElement.parentNode === container) container.removeChild(renderer.domElement)
    },
  }
}
