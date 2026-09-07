import * as THREE from 'three'
import { heightAt } from './terrain'
import { randRange } from './random'

export interface Collider {
  x: number
  z: number
  radius: number
}

export interface Vegetation {
  meshes: THREE.Object3D[]
  colliders: Collider[]
}

/**
 * Trees, rebuilt from scratch to fix the z-fighting the previous version
 * had: that one used one identically-sized, axis-aligned cube per canopy,
 * so two trees spawning near each other produced perfectly coplanar
 * overlapping faces — the classic z-fighting recipe (the GPU can't decide
 * which of two faces at the exact same depth wins, so it flickers between
 * them). Low-poly, jittered icosahedra never share a coincident flat face
 * even when their volumes overlap, so a cluster of three per tree reads as
 * "one lumpy canopy" instead of glitching. Trunks are tapered cylinders
 * instead of boxes for the same "more detailed" ask. Rejection-sampled
 * spacing on top of that keeps whole trees from overlapping at all.
 */
export function generateTrees(rand: () => number, worldHalf: number, count = 14): Vegetation {
  const trunkGeo = new THREE.CylinderGeometry(0.16, 0.26, 3, 6)
  trunkGeo.translate(0, 1.5, 0) // pivot at the base, so it plants on the ground instead of through it
  const foliageGeo = new THREE.IcosahedronGeometry(1, 0)
  const trunkMat = new THREE.MeshStandardMaterial({ color: 0x5a3d24, roughness: 1, flatShading: true })
  const foliageMat = new THREE.MeshStandardMaterial({ color: 0x3f7d32, roughness: 1, flatShading: true })

  const trunkMesh = new THREE.InstancedMesh(trunkGeo, trunkMat, count)
  const foliageMesh = new THREE.InstancedMesh(foliageGeo, foliageMat, count * 3)
  trunkMesh.castShadow = true
  foliageMesh.castShadow = true
  foliageMesh.receiveShadow = true

  const minSpacing = 3.4
  const spots: THREE.Vector2[] = []
  const colliders: Collider[] = []
  const m = new THREE.Matrix4()
  const quat = new THREE.Quaternion()
  let trunkIdx = 0
  let foliageIdx = 0
  let attempts = 0

  while (spots.length < count && attempts < count * 60) {
    attempts++
    const x = Math.floor(rand() * (worldHalf * 2 - 4)) - (worldHalf - 2)
    const z = Math.floor(rand() * (worldHalf * 2 - 4)) - (worldHalf - 2)
    if (spots.some((s) => Math.hypot(s.x - x, s.y - z) < minSpacing)) continue
    spots.push(new THREE.Vector2(x, z))

    const groundY = heightAt(x, z)
    const trunkScale = randRange(rand, 0.85, 1.25)
    const trunkHeightScale = randRange(rand, 0.9, 1.3)
    quat.identity()
    m.compose(
      new THREE.Vector3(x + 0.5, groundY, z + 0.5),
      quat,
      new THREE.Vector3(trunkScale, trunkHeightScale, trunkScale),
    )
    trunkMesh.setMatrixAt(trunkIdx++, m)

    const canopyBaseY = groundY + 3 * trunkHeightScale
    for (let i = 0; i < 3; i++) {
      const r = randRange(rand, 0.9, 1.3) * trunkScale
      quat.setFromEuler(new THREE.Euler(rand() * Math.PI, rand() * Math.PI, rand() * Math.PI))
      m.compose(
        new THREE.Vector3(x + 0.5 + randRange(rand, -0.4, 0.4), canopyBaseY + i * 0.55, z + 0.5 + randRange(rand, -0.4, 0.4)),
        quat,
        new THREE.Vector3(r, r, r),
      )
      foliageMesh.setMatrixAt(foliageIdx++, m)
    }

    colliders.push({ x: x + 0.5, z: z + 0.5, radius: 0.35 * trunkScale })
  }

  trunkMesh.count = trunkIdx
  foliageMesh.count = foliageIdx

  return { meshes: [trunkMesh, foliageMesh], colliders }
}

/** Rocks: same "low-poly, jittered, never axis-aligned" recipe as tree canopies, doubling as extra collision obstacles. */
export function generateRocks(rand: () => number, worldHalf: number, count = 10): Vegetation {
  const rockGeo = new THREE.DodecahedronGeometry(0.6, 0)
  const rockMat = new THREE.MeshStandardMaterial({ color: 0x8a8a8a, roughness: 1, flatShading: true })
  const rockMesh = new THREE.InstancedMesh(rockGeo, rockMat, count)
  rockMesh.castShadow = true
  rockMesh.receiveShadow = true

  const spots: THREE.Vector2[] = []
  const colliders: Collider[] = []
  const m = new THREE.Matrix4()
  const quat = new THREE.Quaternion()
  let idx = 0
  let attempts = 0
  while (spots.length < count && attempts < count * 60) {
    attempts++
    const x = Math.floor(rand() * (worldHalf * 2 - 4)) - (worldHalf - 2)
    const z = Math.floor(rand() * (worldHalf * 2 - 4)) - (worldHalf - 2)
    if (spots.some((s) => Math.hypot(s.x - x, s.y - z) < 2.5)) continue
    spots.push(new THREE.Vector2(x, z))

    const groundY = heightAt(x, z)
    const scale = randRange(rand, 0.6, 1.2)
    quat.setFromEuler(new THREE.Euler(rand() * Math.PI, rand() * Math.PI, rand() * Math.PI))
    m.compose(new THREE.Vector3(x + 0.5, groundY + 0.3 * scale, z + 0.5), quat, new THREE.Vector3(scale, scale, scale))
    rockMesh.setMatrixAt(idx++, m)
    colliders.push({ x: x + 0.5, z: z + 0.5, radius: 0.5 * scale })
  }
  rockMesh.count = idx
  return { meshes: [rockMesh], colliders }
}
