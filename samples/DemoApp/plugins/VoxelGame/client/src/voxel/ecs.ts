// A small, real Entity-Component-System — hand-rolled rather than an npm
// dependency, on purpose: it's simple enough to read end-to-end in one file,
// and this plugin already treats "no dependency beyond three" as a feature
// (see world.ts). An entity is just a numeric id; components are plain data
// keyed by a string type name in a per-type Map<entityId, data>; a "system"
// is nothing special — just a plain function that queries the world and
// mutates whatever components it cares about once per frame (see
// player.ts's PlayerController.update and particles.ts's ParticleSystem.update).
//
// Not everything in this game is an entity — bulk terrain, trees, rocks and
// the wind-swaying grass are static/GPU-driven and never need per-frame CPU
// state, so they stay plain THREE.InstancedMesh objects (see terrain.ts,
// trees.ts, grass.ts). The ECS below is reserved for things that actually
// have per-frame simulation state: the player (physics + collision) and
// particles (spawn → integrate → despawn) — that's a deliberate choice, not
// a gap in coverage.
export type ComponentType = string

export class World {
  private nextEntityId = 1
  private entities = new Set<number>()
  private stores = new Map<ComponentType, Map<number, unknown>>()

  createEntity(): number {
    const id = this.nextEntityId++
    this.entities.add(id)
    return id
  }

  destroyEntity(id: number): void {
    this.entities.delete(id)
    for (const store of this.stores.values()) store.delete(id)
  }

  add<T>(id: number, type: ComponentType, data: T): T {
    let store = this.stores.get(type)
    if (!store) {
      store = new Map()
      this.stores.set(type, store)
    }
    store.set(id, data)
    return data
  }

  get<T>(id: number, type: ComponentType): T | undefined {
    return this.stores.get(type)?.get(id) as T | undefined
  }

  has(id: number, type: ComponentType): boolean {
    return this.stores.get(type)?.has(id) ?? false
  }

  remove(id: number, type: ComponentType): void {
    this.stores.get(type)?.delete(id)
  }

  /** Every entity id that has all of `types` — the "query" a system iterates. */
  query(...types: ComponentType[]): number[] {
    if (types.length === 0) return [...this.entities]
    const stores = types.map((t) => this.stores.get(t))
    const first = stores[0]
    if (!first) return []
    const rest = stores.slice(1)
    const result: number[] = []
    for (const id of first.keys()) {
      if (rest.every((store) => store?.has(id))) result.push(id)
    }
    return result
  }
}
