import * as THREE from 'three'
import { heightAt } from './terrain'
import { randRange } from './random'
import type { Collider } from './trees'

export interface GrassField {
  mesh: THREE.InstancedMesh
  /** Advances the wind — cheap: one uniform write, however many blades exist. */
  update(elapsed: number): void
}

/**
 * Wind-swaying grass tufts: two crossed planes per tuft (the classic
 * billboard-grass trick — always shows a full silhouette, not just an edge-
 * on sliver, from any angle). The sway itself runs entirely on the GPU, via
 * a small vertex-shader patch (`onBeforeCompile`) driven by one `uTime`
 * uniform plus a per-instance `phase` attribute for variety — so however
 * many thousand blades exist, there is exactly zero per-frame CPU work for
 * them. That's a deliberate contrast with particles.ts's ParticleSystem,
 * which *does* need a real per-particle CPU update every frame (its motion
 * is one-shot physics, not a repeating shader function) — two different
 * animation strategies, used where each one actually fits.
 */
export function createGrassField(rand: () => number, worldHalf: number, avoid: Collider[]): GrassField {
  const bladeGeo = new THREE.PlaneGeometry(0.5, 0.7, 1, 4)
  bladeGeo.translate(0, 0.35, 0) // pivot at the base, so the shader bends it instead of translating the whole blade

  const roots: THREE.Vector3[] = []
  const attemptCount = worldHalf * worldHalf * 3
  for (let i = 0; i < attemptCount; i++) {
    const x = randRange(rand, -worldHalf + 1, worldHalf - 1)
    const z = randRange(rand, -worldHalf + 1, worldHalf - 1)
    if (avoid.some((a) => Math.hypot(a.x - x, a.z - z) < a.radius + 0.3)) continue
    roots.push(new THREE.Vector3(x, heightAt(Math.round(x), Math.round(z)), z))
  }

  const count = roots.length * 2 // two crossed planes per tuft
  const phase = new Float32Array(count)
  const timeUniform = { value: 0 }
  const material = new THREE.MeshStandardMaterial({ color: 0x6cbf4a, roughness: 1, side: THREE.DoubleSide })
  material.onBeforeCompile = (shader) => {
    shader.uniforms.uTime = timeUniform
    shader.vertexShader = shader.vertexShader
      .replace('#include <common>', ['attribute float phase;', 'uniform float uTime;', '#include <common>'].join('\n'))
      .replace(
        '#include <begin_vertex>',
        [
          '#include <begin_vertex>',
          // uv.y is 0 at the base, 1 at the tip, so the bend grows toward
          // the top of the blade instead of the whole thing translating.
          'float sway = sin(uTime * 1.6 + phase) * 0.16 * uv.y;',
          'transformed.x += sway;',
          'transformed.z += sway * 0.6;',
        ].join('\n'),
      )
  }

  const mesh = new THREE.InstancedMesh(bladeGeo, material, count)
  mesh.geometry.setAttribute('phase', new THREE.InstancedBufferAttribute(phase, 1))
  mesh.receiveShadow = true

  const m = new THREE.Matrix4()
  const q = new THREE.Quaternion()
  const up = new THREE.Vector3(0, 1, 0)
  let idx = 0
  for (const root of roots) {
    const baseAngle = rand() * Math.PI
    const bladePhase = rand() * Math.PI * 2
    const scale = randRange(rand, 0.8, 1.3)
    for (let side = 0; side < 2; side++) {
      q.setFromAxisAngle(up, baseAngle + (side * Math.PI) / 2)
      m.compose(root, q, new THREE.Vector3(scale, scale, scale))
      mesh.setMatrixAt(idx, m)
      phase[idx] = bladePhase
      idx++
    }
  }
  mesh.count = idx
  mesh.geometry.attributes.phase.needsUpdate = true

  return {
    mesh,
    update(elapsed: number): void {
      timeUniform.value = elapsed
    },
  }
}
