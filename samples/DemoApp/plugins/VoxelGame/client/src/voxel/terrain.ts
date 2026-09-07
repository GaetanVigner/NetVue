import * as THREE from 'three'

// World extent: columns span [-WORLD_HALF, WORLD_HALF) on both x and z.
export const WORLD_HALF = 16

// Deterministic rolling-hills heightmap — a small sum of sines/cosines
// (cheap "value noise" stand-in) instead of a real Perlin/Simplex library,
// good enough for a demo world and keeps this plugin dependency-free beyond
// `three`. Shared by terrain generation, tree/rock/grass placement, and the
// player's ground-following physics (see player.ts) — one function, one
// source of truth for "how tall is the world at (x, z)".
export function heightAt(x: number, z: number): number {
  const n =
    Math.sin(x * 0.15) * Math.cos(z * 0.15) * 2 +
    Math.sin(x * 0.05 + z * 0.1) * 3 +
    Math.cos(x * 0.31) * Math.sin(z * 0.27) * 0.8
  return Math.max(1, Math.round(n + 4))
}

export interface TerrainMeshes {
  topMesh: THREE.InstancedMesh
  fillMesh: THREE.InstancedMesh
  topPositions: THREE.Vector3[]
  geometry: THREE.BoxGeometry
  materials: THREE.Material[]
}

// Headroom so blocks placed by the player (see world.ts's addTopInstance)
// don't need topMesh reallocated into a bigger mesh mid-game.
const MAX_EXTRA_BLOCKS = 512

/**
 * Two InstancedMeshes: `top` (the visible grass cap of each column — the
 * only surface the player can break/place against) and `fill` (the dirt
 * strata underneath, purely decorative — visible on cliff faces, never
 * edited). Both cast/receive shadows from the directional "sun" light (see
 * world.ts) so hills actually shade each other instead of looking flat.
 */
export function generateTerrain(rand: () => number): TerrainMeshes {
  const box = new THREE.BoxGeometry(1, 1, 1)
  const grassSide = new THREE.MeshStandardMaterial({ color: 0x8a6a3f, roughness: 1 })
  const grassTop = new THREE.MeshStandardMaterial({ color: 0x5b9a3c, roughness: 1 })
  const dirtMat = new THREE.MeshStandardMaterial({ color: 0x6b4a2f, roughness: 1 })
  // BoxGeometry ships six pre-defined material groups (px, nx, py, ny, pz, nz)
  // so this array maps 1:1 onto right/left/top/bottom/front/back.
  const topMaterials = [grassSide, grassSide, grassTop, dirtMat, grassSide, grassSide]

  const columns: Array<{ x: number; z: number; height: number }> = []
  let fillCount = 0
  for (let x = -WORLD_HALF; x < WORLD_HALF; x++) {
    for (let z = -WORLD_HALF; z < WORLD_HALF; z++) {
      const h = heightAt(x, z)
      columns.push({ x, z, height: h })
      fillCount += Math.max(0, h - 1)
    }
  }

  const topMesh = new THREE.InstancedMesh(box, topMaterials, columns.length + MAX_EXTRA_BLOCKS)
  topMesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage)
  topMesh.castShadow = true
  topMesh.receiveShadow = true

  const fillMesh = new THREE.InstancedMesh(box, dirtMat, Math.max(fillCount, 1))
  fillMesh.instanceMatrix.setUsage(THREE.StaticDrawUsage)
  // Not a shadow caster: it's the hidden underside of the terrain (only its
  // own cliff-face geometry is ever visible), so casting would just spend
  // shadow-map resolution on blocks nothing else can see the shadow of.
  fillMesh.receiveShadow = true

  const topPositions: THREE.Vector3[] = []
  const m = new THREE.Matrix4()
  const color = new THREE.Color()
  let fillIndex = 0
  for (const { x, z, height } of columns) {
    const topY = height - 1
    m.setPosition(x + 0.5, topY + 0.5, z + 0.5)
    const idx = topPositions.length
    topMesh.setMatrixAt(idx, m)
    // Per-instance colour tint, baked once — breaks up what would otherwise
    // be a perfectly flat, uniform field of identical green.
    const tint = 0.85 + rand() * 0.3
    color.setRGB(tint, tint, tint)
    topMesh.setColorAt(idx, color)
    topPositions.push(new THREE.Vector3(x + 0.5, topY + 0.5, z + 0.5))
    for (let y = 0; y < topY; y++) {
      m.setPosition(x + 0.5, y + 0.5, z + 0.5)
      fillMesh.setMatrixAt(fillIndex++, m)
    }
  }
  topMesh.count = topPositions.length
  fillMesh.count = fillIndex
  if (topMesh.instanceColor) topMesh.instanceColor.needsUpdate = true

  return { topMesh, fillMesh, topPositions, geometry: box, materials: [grassSide, grassTop, dirtMat] }
}
