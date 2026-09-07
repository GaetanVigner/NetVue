import * as THREE from 'three'
import { PointerLockControls } from 'three/examples/jsm/controls/PointerLockControls.js'
import { World } from './ecs'
import { heightAt } from './terrain'
import type { Collider } from './trees'

const EYE_HEIGHT = 1.7
const MOVE_SPEED = 5 // world units / second
const JUMP_SPEED = 6
const GRAVITY = 16
const CLIMB_SPEED = 6 // capped so stepping onto a higher block climbs smoothly instead of teleporting up
const PLAYER_RADIUS = 0.4

const PHYSICS = 'playerPhysics'

interface PlayerPhysics {
  verticalVelocity: number
  grounded: boolean
}

/**
 * The player as an ECS entity: its only component is PlayerPhysics
 * (vertical velocity + grounded flag) — everything else (position, look
 * direction) is owned by three.js's own camera/PointerLockControls, so
 * there's no point duplicating it as components. `update()` is this
 * entity's system: read input, resolve collisions, integrate gravity.
 */
export class PlayerController {
  readonly controls: PointerLockControls
  private readonly entity: number
  private readonly world: World
  private readonly keys = new Set<string>()
  private readonly onKeyDown: (e: KeyboardEvent) => void
  private readonly onKeyUp: (e: KeyboardEvent) => void

  constructor(
    world: World,
    camera: THREE.Camera,
    domElement: HTMLElement,
    private readonly colliders: Collider[],
    private readonly worldHalf: number,
  ) {
    this.world = world
    this.controls = new PointerLockControls(camera, domElement)
    this.entity = world.createEntity()
    world.add<PlayerPhysics>(this.entity, PHYSICS, { verticalVelocity: 0, grounded: true })

    this.onKeyDown = (e) => {
      this.keys.add(e.code)
      if (e.code === 'Space') {
        const physics = this.world.get<PlayerPhysics>(this.entity, PHYSICS)!
        if (physics.grounded) {
          physics.verticalVelocity = JUMP_SPEED
          physics.grounded = false
        }
      }
    }
    this.onKeyUp = (e) => this.keys.delete(e.code)
    window.addEventListener('keydown', this.onKeyDown)
    window.addEventListener('keyup', this.onKeyUp)
  }

  update(dt: number): void {
    const obj = this.controls.getObject()

    const forwardInput =
      (this.keys.has('KeyW') || this.keys.has('ArrowUp') ? 1 : 0) - (this.keys.has('KeyS') || this.keys.has('ArrowDown') ? 1 : 0)
    const rightInput =
      (this.keys.has('KeyD') || this.keys.has('ArrowRight') ? 1 : 0) - (this.keys.has('KeyA') || this.keys.has('ArrowLeft') ? 1 : 0)
    if (forwardInput !== 0) this.controls.moveForward(forwardInput * MOVE_SPEED * dt)
    if (rightInput !== 0) this.controls.moveRight(rightInput * MOVE_SPEED * dt)

    // Push the player out of any tree trunk / rock it's walked into — a 2D
    // circle-vs-circle resolve (trees/rocks are treated as infinitely tall
    // cylinders, which is all a ground-level first-person game ever needs,
    // rather than true 3D collision meshes).
    for (const c of this.colliders) {
      const dx = obj.position.x - c.x
      const dz = obj.position.z - c.z
      const dist = Math.hypot(dx, dz)
      const minDist = c.radius + PLAYER_RADIUS
      if (dist > 0 && dist < minDist) {
        const push = minDist - dist
        obj.position.x += (dx / dist) * push
        obj.position.z += (dz / dist) * push
      }
    }

    obj.position.x = THREE.MathUtils.clamp(obj.position.x, -this.worldHalf + 0.5, this.worldHalf - 0.5)
    obj.position.z = THREE.MathUtils.clamp(obj.position.z, -this.worldHalf + 0.5, this.worldHalf - 0.5)

    const targetY = heightAt(Math.round(obj.position.x - 0.5), Math.round(obj.position.z - 0.5)) + EYE_HEIGHT
    const physics = this.world.get<PlayerPhysics>(this.entity, PHYSICS)!

    if (!physics.grounded) {
      // Actual gravity while jumping/falling, instead of snapping straight
      // to the ground height every frame — this is what makes a jump feel
      // like an arc and stepping off a ledge feel like a fall.
      physics.verticalVelocity -= GRAVITY * dt
      obj.position.y += physics.verticalVelocity * dt
      if (obj.position.y <= targetY) {
        obj.position.y = targetY
        physics.verticalVelocity = 0
        physics.grounded = true
      }
    } else if (targetY > obj.position.y + 0.001) {
      // Walked onto a higher block: climb at a capped speed rather than
      // popping straight up onto it.
      obj.position.y = Math.min(obj.position.y + CLIMB_SPEED * dt, targetY)
    } else if (targetY < obj.position.y - 0.001) {
      // Walked off a ledge: fall from here instead of instantly dropping to
      // the new, lower ground height.
      physics.grounded = false
    }
  }

  dispose(): void {
    window.removeEventListener('keydown', this.onKeyDown)
    window.removeEventListener('keyup', this.onKeyUp)
    this.world.destroyEntity(this.entity)
    this.controls.dispose()
  }
}
