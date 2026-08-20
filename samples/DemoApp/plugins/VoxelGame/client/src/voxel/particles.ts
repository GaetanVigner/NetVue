import * as THREE from 'three'
import { World } from './ecs'
import { randRange } from './random'

const POSITION = 'particlePosition'
const VELOCITY = 'particleVelocity'
const LIFE = 'particleLife'

interface Life {
  age: number
  maxLife: number
  slot: number
}

/**
 * A fixed-size pool of particles, backed by one InstancedMesh and driven by
 * the ECS: each live particle is a real entity (Position + Velocity + Life
 * components), and `update()` is a system — it queries the world, integrates
 * gravity, and despawns anything whose life ran out. "Dead" pool slots are
 * just parked off-world with a zero-scale matrix and reused by the next
 * spawn, so spawning never allocates a new mesh or resizes anything.
 *
 * This is the ECS's one true per-frame simulation loop in this game (the
 * player's is the other, in player.ts) — contrast with the wind-swaying
 * grass (grass.ts), which animates thousands of blades with zero per-frame
 * CPU cost by pushing the work onto a GPU shader instead. Different kinds of
 * motion call for different strategies; a one-shot "fly out, fall, fade"
 * burst is naturally a CPU-side simulation, a repeating waveform naturally
 * belongs on the GPU.
 */
export class ParticleSystem {
  readonly mesh: THREE.InstancedMesh
  private readonly world: World
  private readonly freeSlots: number[] = []
  private readonly matrix = new THREE.Matrix4()
  private readonly quat = new THREE.Quaternion()
  private readonly scaleVec = new THREE.Vector3()
  private readonly hiddenMatrix = new THREE.Matrix4().makeScale(0, 0, 0)

  constructor(world: World, capacity: number) {
    this.world = world
    const geo = new THREE.BoxGeometry(0.14, 0.14, 0.14)
    const material = new THREE.MeshStandardMaterial({ color: 0xffffff, roughness: 1 })
    this.mesh = new THREE.InstancedMesh(geo, material, capacity)
    this.mesh.instanceMatrix.setUsage(THREE.DynamicDrawUsage)
    this.mesh.count = capacity
    this.mesh.frustumCulled = false // the pool is scattered across the whole world; not worth bounding
    for (let i = 0; i < capacity; i++) {
      this.mesh.setMatrixAt(i, this.hiddenMatrix)
      this.freeSlots.push(i)
    }
  }

  /** Spawns up to `count` particles (fewer if the pool is nearly full) at `origin`, tinted `colorHex`. */
  spawnBurst(origin: THREE.Vector3, colorHex: number, count: number): void {
    const color = new THREE.Color(colorHex)
    for (let i = 0; i < count && this.freeSlots.length > 0; i++) {
      const slot = this.freeSlots.pop()!
      const entity = this.world.createEntity()
      this.world.add(entity, POSITION, origin.clone())
      this.world.add(
        entity,
        VELOCITY,
        new THREE.Vector3(randRange(Math.random, -1.5, 1.5), randRange(Math.random, 1.5, 4.5), randRange(Math.random, -1.5, 1.5)),
      )
      this.world.add<Life>(entity, LIFE, { age: 0, maxLife: randRange(Math.random, 0.4, 0.8), slot })
      this.mesh.setColorAt(slot, color)
    }
    if (this.mesh.instanceColor) this.mesh.instanceColor.needsUpdate = true
  }

  /** The system: integrates gravity, advances age, despawns anything whose life ran out. */
  update(dt: number): void {
    let dirty = false
    for (const entity of this.world.query(POSITION, VELOCITY, LIFE)) {
      const pos = this.world.get<THREE.Vector3>(entity, POSITION)!
      const vel = this.world.get<THREE.Vector3>(entity, VELOCITY)!
      const life = this.world.get<Life>(entity, LIFE)!

      vel.y -= 9 * dt
      pos.addScaledVector(vel, dt)
      life.age += dt
      dirty = true

      if (life.age >= life.maxLife) {
        this.mesh.setMatrixAt(life.slot, this.hiddenMatrix)
        this.freeSlots.push(life.slot)
        this.world.destroyEntity(entity)
        continue
      }

      const scale = 1 - life.age / life.maxLife // shrink-to-nothing instead of fading (no alpha blending needed, no sorting glitches)
      this.scaleVec.set(scale, scale, scale)
      this.matrix.compose(pos, this.quat, this.scaleVec)
      this.mesh.setMatrixAt(life.slot, this.matrix)
    }
    if (dirty) this.mesh.instanceMatrix.needsUpdate = true
  }
}

export interface Fireflies {
  mesh: THREE.InstancedMesh
  update(elapsed: number, dt: number): void
}

/**
 * Purely cosmetic ambient particles — gently drifting, glowing, and never
 * despawning, so unlike the break-burst pool above these are plain arrays,
 * not ECS entities. Nothing here needs to be queried or composed with other
 * systems; giving it entity/component overhead would just be ceremony.
 */
export function createFireflies(worldHalf: number, count = 24): Fireflies {
  const geo = new THREE.SphereGeometry(0.05, 6, 6)
  const material = new THREE.MeshBasicMaterial({ color: 0xffe9a8 }) // unlit: glows regardless of the sun/shadow setup
  const mesh = new THREE.InstancedMesh(geo, material, count)
  mesh.frustumCulled = false

  const state = Array.from({ length: count }, () => ({
    x: randRange(Math.random, -worldHalf + 2, worldHalf - 2),
    z: randRange(Math.random, -worldHalf + 2, worldHalf - 2),
    baseY: randRange(Math.random, 1.5, 4),
    phase: Math.random() * Math.PI * 2,
    driftAngle: Math.random() * Math.PI * 2,
  }))

  const m = new THREE.Matrix4()
  return {
    mesh,
    update(elapsed: number, dt: number): void {
      for (let i = 0; i < state.length; i++) {
        const s = state[i]
        s.driftAngle += (Math.random() - 0.5) * dt
        s.x = THREE.MathUtils.clamp(s.x + Math.cos(s.driftAngle) * dt * 0.3, -worldHalf + 1, worldHalf - 1)
        s.z = THREE.MathUtils.clamp(s.z + Math.sin(s.driftAngle) * dt * 0.3, -worldHalf + 1, worldHalf - 1)
        const y = s.baseY + Math.sin(elapsed * 1.2 + s.phase) * 0.4
        m.setPosition(s.x, y, s.z)
        mesh.setMatrixAt(i, m)
      }
      mesh.instanceMatrix.needsUpdate = true
    },
  }
}
