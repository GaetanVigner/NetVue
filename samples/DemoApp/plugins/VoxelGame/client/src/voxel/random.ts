// Deterministic PRNG (mulberry32) so a given seed always produces the same
// world layout — the landing-card preview and the full-screen game each
// mount their own instance of everything, but both should render "the same
// place", not two different random worlds.
export function mulberry32(seed: number): () => number {
  let a = seed
  return () => {
    a |= 0
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

export function randRange(rand: () => number, min: number, max: number): number {
  return min + rand() * (max - min)
}
