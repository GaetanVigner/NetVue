import { bench, describe } from 'vitest'
import * as THREE from 'three'
import { heightAt, generateTerrain, WORLD_HALF } from './terrain.js'
import { createFireflies } from './particles.js'

/**
 * Where the voxel plugin's CPU time actually goes — the question behind "would
 * WebAssembly help here".
 *
 * WASM pays for itself on sustained numeric work over typed arrays, where the
 * cost of crossing the JS boundary is amortised across a large buffer. It loses
 * on small, scattered, object-shaped work, because marshalling into linear
 * memory costs more than the arithmetic saved. So the useful measurement is not
 * "how fast is this" but "how much arithmetic is there, and is it in one place".
 *
 * Two categories, and they answer differently:
 *
 *  - ONE-SHOT: terrain generation, run once when the page opens. Even a large
 *    cost here is a loading cost, not a frame cost.
 *  - PER FRAME: what runs inside requestAnimationFrame, against a 16.6 ms budget
 *    at 60 fps. This is the only category where a speed-up is felt as
 *    smoothness.
 *
 *   npx vitest bench --run --dir samples/DemoApp/plugins/VoxelGame/client/src
 */

// A deterministic stand-in for the game's seeded RNG, so terrain generation
// measures generation rather than Math.random.
function seededRandom(seed = 1): () => number {
  let state = seed
  return () => {
    state = (state * 1664525 + 1013904223) >>> 0
    return state / 0x100000000
  }
}

describe('one-shot: runs once when the page opens', () => {
  // 32x32 columns. The trig in heightAt is the only real arithmetic in the
  // plugin, and this is the loop that calls it most.
  bench('generateTerrain — the whole 32x32 world', () => {
    const terrain = generateTerrain(seededRandom())
    terrain.geometry.dispose()
    terrain.materials.forEach((m) => m.dispose())
    terrain.topMesh.dispose()
    terrain.fillMesh.dispose()
  })

  // Isolated from the three.js allocation around it, so the split between
  // "arithmetic" and "building meshes" is visible. A WASM port could only
  // address this half.
  bench('heightAt over the same 1024 columns — arithmetic only', () => {
    let sink = 0
    for (let x = -WORLD_HALF; x < WORLD_HALF; x++) {
      for (let z = -WORLD_HALF; z < WORLD_HALF; z++) {
        sink += heightAt(x, z)
      }
    }
    if (sink === -1) throw new Error('unreachable')
  })
})

describe('per frame: against a 16.6 ms budget at 60 fps', () => {
  const fireflies = createFireflies(WORLD_HALF)
  let elapsed = 0

  // The grass field's update writes a single shader uniform -- its sway is a
  // vertex shader, so the CPU does nothing per blade. Measured anyway, because
  // "the grass animation" is exactly the kind of thing someone assumes is the
  // expensive part.
  bench('fireflies.update — 24 entities', () => {
    elapsed += 1 / 60
    fireflies.update(elapsed, 1 / 60)
  })

  // The player's ground-following physics calls heightAt a handful of times per
  // frame. This is a generous upper bound on that.
  bench('heightAt x8 — a frame of player physics', () => {
    let sink = 0
    for (let i = 0; i < 8; i++) {
      sink += heightAt(i * 0.7, i * 1.3)
    }
    if (sink === -1) throw new Error('unreachable')
  })

  // For scale: one three.js matrix composition, the unit of work the renderer
  // does per instanced object. If per-frame CPU cost lives anywhere, it is here
  // and inside renderer.render -- neither of which a WASM port of the game logic
  // would touch, because both are three.js internals reaching the GPU.
  const matrix = new THREE.Matrix4()
  bench('one Matrix4.setPosition — for scale', () => {
    matrix.setPosition(1.5, 2.5, 3.5)
  })
})
