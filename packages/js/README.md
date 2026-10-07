# NetVue JS packages

- **@gaetanvigner/plugin-sdk** — the `PluginHost` type a plugin's client bundle is
  handed (and the `MenuEntry`/`CardEntry`/`EventHandler`/`MenuAction` shapes
  its methods take), plus `vite-plugin.ts`'s `netVuePlugin()` wrapping a
  plugin's `vite.config.ts` boilerplate (library mode, `vue`/`vue-router`
  external, `dist/index.js` output). Referenced by a plugin's `client/`
  project.
- **@gaetanvigner/client** — the host app's shell: `registerExtension`/
  `overrideComponent`/`getExtensions` (`registry.ts`), `createPluginHost`
  (`host.ts`), `loadPlugins` (`loader.ts`), the startup-overlay polling +
  default loading screen (`startup/`), `ExtensionPoint`, and the top-level
  `createNetVueClient(options)` bootstrap (named to avoid literally
  containing "NetVueApp" — see the comment above its definition for why
  that matters). Its `vite-plugin.ts` (`netVue()`)
  injects the vue/vue-router import map into `index.html` and serves/emits
  the shim files dynamically-loaded plugin bundles resolve them through.
  Referenced only by the host app's Client project.

  Also exports the four modularity primitives beyond `registerExtension`
  (`menu.ts`, `cards.ts`, `events.ts`, `modal.ts`) — see below.

## Server events and the lifecycle

`serverEvents.ts` is the client end of NetVue.Host's `GET /events`
(Server-Sent Events, fed by the .NET `AppEventBus`):

- **`connectServerEvents()`** opens the channel (idempotent;
  `createNetVueClient` does it once startup is done). `EventSource` handles
  reconnection itself, which is what makes a page reload survivable.
- **`onServerEvent(name, handler)`** → unsubscribe function. One listener
  per name on the source, however many subscribers; a throwing handler is
  contained. **`useServerEvents`** is the same inside a Vue effect scope,
  unsubscribing when the scope is disposed. A plugin bundle gets it as
  `host.onServerEvent`.
- **`fetchLifecycle()`**, **`requestReload(reason)`** wrap `GET /lifecycle`
  and `POST /lifecycle/reload` (a 409 answer carries the app's own refusal
  reason). **`watchLifecycle()`** reloads the page on `lifecycle.reloading`
  — `createNetVueClient` installs it, so an app never reloads the page
  itself after asking for a reload: the host announces, every connected
  shell reacts.

## Beyond extension points: menu, cards, event hooks, modals

`registerExtension`/`overrideComponent` (stack into a named slot / replace a
whole component, no ordering-conflict handling beyond `order`) are still
there and still the right choice for a lot of cases. These four add
`priority`-based conflict resolution and, for menu/cards, a live category
dictionary — reach for them when more than one plugin might reasonably want
the same named spot and it matters who wins:

- **`registerMenuEntry(entry)`** / **`getMenu()`** — `entry.category` groups
  entries into a `Map<string, MenuEntry[]>` built on the fly (the first
  registration into a new category name creates it — nothing to
  predeclare). `entry.id` is unique across the *whole* menu, not just its
  category: registering an existing id replaces it if `priority` is >= the
  existing entry's (default priority `0`), logging a warning either way
  there was a real conflict. An app renders `getMenu()` however it wants —
  this only owns the data/conflict-resolution, not any UI.
- **`registerCard(entry)`** / **`getCards(listName)`** — same replace
  convention as menu entries, but `entry.id` only has to be unique within
  `entry.listName` (two different lists can reuse an id freely). This is
  the mechanism to reach for over `registerExtension` once "a plugin might
  want to replace another plugin's card" is a real scenario, not just
  "stack everything."
- **`registerEventHook(eventName, handler, priority?)`** / **`runEvent(eventName, args, defaultBehavior)`**
  — a priority-ordered interceptor chain, not just registration: each
  handler gets `(args, next)` and decides, per call, whether to call
  `next()` and fall through (optionally transforming the result — "wrap")
  or not call it at all (nothing lower in the chain runs, including
  `defaultBehavior` — "override"). Highest priority runs first. This is the
  actual "let a plugin override behavior" primitive; the others are all
  UI-registration.
- **`openModal(component, props?)`** / **`closeModal()`** / **`ModalHost`**
  — a single modal slot; mount `<ModalHost />` once at the app root (a
  sibling of `<RouterView>`) and any plugin can call `host.openModal(...)`
  to show its own screen without needing its own route. The opened
  component receives an `onClose` prop wired to `closeModal()` alongside
  whatever props were passed. For a screen that needs to be a real,
  separate OS window instead (its own taskbar entry, pinned to a specific
  monitor, surviving the host process crashing) that's a NetVue.Host-level
  concern, not this one — not implemented yet.

Both build with plain `tsc` (`npm run build` / `npm run dev` for a watch
build) — the two components that would otherwise be `.vue` SFCs
(`StartupOverlay`, `ExtensionPoint`) are written as plain `h()` render
functions instead, specifically so this package doesn't need
`@vitejs/plugin-vue`/`vue-tsc` in its own build step.

## Sharing more than vue/vue-router with plugins

vue/vue-router are always shared between the host and its plugins. An app
that wants to share something else too (a UI library whose components use
`inject()` to read context, say) has three matching options, all optional:

- `extraGlobals` on `createNetVueClient`/`createPluginHost` (`@gaetanvigner/client`)
  — extra values to expose on `window` for plugins to read.
- `extraImports` on `netVue()` (`@gaetanvigner/client/vite-plugin`) — extra entries
  merged into the same import map, pointing at shim files under the app's
  own `public/` (Vite serves those natively, nothing plugin-specific needed).
- `extraExternal` on `netVuePlugin()` (`@gaetanvigner/plugin-sdk/vite-plugin`) —
  extra module specifiers a plugin's own build should leave external rather
  than bundle, matching the `extraImports` keys above.

`samples/DemoApp` uses all three to share specific `primevue/*` components —
see its `NetVueTemplate.Demo.Client/src/main.ts` and `vite.config.ts`, and
either plugin's `client/vite.config.ts`, for a concrete example.

## Local development (current setup)

These two packages are themselves an npm workspace (`workspaces` in the
repo root `package.json`) — `@gaetanvigner/client`'s dependency on
`@gaetanvigner/plugin-sdk` resolves via a symlink, not a registry, as long as
`npm install` runs from the repo root. Build order still matters:
`plugin-sdk` first (`npm run build --workspace=@gaetanvigner/plugin-sdk`), since
`client`'s build resolves its types/`dist/` output, not its source.

No real registry yet for anything *outside* this repo, so those are served
from a local Verdaccio registry
(`tools/verdaccio/`, see the repo root [README](../../README.md)) instead of
`npmjs.org`. Once the `@gaetanvigner` scope is registered in this machine's global
npm config (a one-time `npm config set @gaetanvigner:registry http://127.0.0.1:4873
--location=global`) and the registry is running (`npm run registry` from the
repo root), **any** `npm install` — in this repo, a scaffolded sample, or a
project scaffolded entirely outside this repo — resolves `@gaetanvigner/client`
and `@gaetanvigner/plugin-sdk` normally, no per-project step needed.

After editing a package's source, republish it so consumers pick up the
change:

```bash
npm run publish:local   # from the repo root — builds + republishes both packages
```

Then `npm install` (or delete `node_modules` first for a clean pull) in
whatever project consumes them.

## Switching to a real registry later

Stop the local registry and remove the `@gaetanvigner:registry` override (`npm
config delete @gaetanvigner:registry --location=global`), then publish for real —
nothing in a scaffolded `package.json` needs to change, since it always
declared these as normal `dependencies`; only where they resolved from was
ever local-only.

## Tests

Both packages use Vitest (`npm test` inside either, after `npm install`).
Registry-style modules with module-level singleton state and no reset export
(`registry.ts`, `menu.ts`, `cards.ts`, `events.ts`) are tested via
`vi.resetModules()` + a fresh dynamic `import()` per test, giving each test
its own clean slate without relying on unique key names. `modal.ts` and
`host.ts` deliberately *don't* use that pattern — they import real runtime
`vue`/`vue-router` values, and resetting the module registry risks pulling
in a second, distinct copy of `vue` from the one the test file's own
top-level import is bound to; those tests reset state via the module's own
public functions (`closeModal()`) or unique keys instead.

`netvue-plugin-sdk`'s tests run in a plain Node environment (pure config-
object assertions, no DOM); `netvue-client`'s run under `jsdom` since most
of it touches `window`/`document`.
