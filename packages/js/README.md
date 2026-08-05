# NetVue JS packages

- **@netvue/plugin-sdk** — the `PluginHost` type a plugin's client bundle is
  handed, plus `vite-plugin.ts`'s `netVuePlugin()` wrapping a plugin's
  `vite.config.ts` boilerplate (library mode, `vue`/`vue-router` external,
  `dist/index.js` output). Referenced by a plugin's `client/` project.
- **@netvue/client** — the host app's shell: `registerExtension`/
  `overrideComponent`/`getExtensions` (`registry.ts`), `createPluginHost`
  (`host.ts`), `loadPlugins` (`loader.ts`), the startup-overlay polling +
  default loading screen (`startup/`), `ExtensionPoint`, and the top-level
  `createNetVueClient(options)` bootstrap (named to avoid literally
  containing "NetVueApp" — see the comment above its definition for why
  that matters). Its `vite-plugin.ts` (`netVue()`)
  injects the vue/vue-router import map into `index.html` and serves/emits
  the shim files dynamically-loaded plugin bundles resolve them through.
  Referenced only by the host app's Client project.

Both build with plain `tsc` (`npm run build` / `npm run dev` for a watch
build) — the two components that would otherwise be `.vue` SFCs
(`StartupOverlay`, `ExtensionPoint`) are written as plain `h()` render
functions instead, specifically so this package doesn't need
`@vitejs/plugin-vue`/`vue-tsc` in its own build step.

## Sharing more than vue/vue-router with plugins

vue/vue-router are always shared between the host and its plugins. An app
that wants to share something else too (a UI library whose components use
`inject()` to read context, say) has three matching options, all optional:

- `extraGlobals` on `createNetVueClient`/`createPluginHost` (`@netvue/client`)
  — extra values to expose on `window` for plugins to read.
- `extraImports` on `netVue()` (`@netvue/client/vite-plugin`) — extra entries
  merged into the same import map, pointing at shim files under the app's
  own `public/` (Vite serves those natively, nothing plugin-specific needed).
- `extraExternal` on `netVuePlugin()` (`@netvue/plugin-sdk/vite-plugin`) —
  extra module specifiers a plugin's own build should leave external rather
  than bundle, matching the `extraImports` keys above.

`samples/DemoApp` uses all three to share specific `primevue/*` components —
see its `NetVueTemplate.Demo.Client/src/main.ts` and `vite.config.ts`, and
either plugin's `client/vite.config.ts`, for a concrete example.

## Local development (current setup)

No real registry yet, so these are consumed via `npm link`, once per
machine:

```bash
cd packages/js/netvue-plugin-sdk && npm install && npm run build && npm link
cd packages/js/netvue-client && npm install && npm link @netvue/plugin-sdk && npm run build && npm link
```

Then, in any Client/plugin-client project (including one scaffolded outside
this repo) that already declares these as normal dependencies in
`package.json`, link by **folder path**, not package name — as the *first*
install step, before any plain `npm install`:

```bash
npm link "<repo-root>\packages\js\netvue-client"
# plugin clients link plugin-sdk instead:
npm link "<repo-root>\packages\js\netvue-plugin-sdk"
```

(`npm link <package-name>` looks tempting, but on current npm it tries a
registry lookup first and 404s for an unpublished scoped package — `npm
link <path>` skips that and resolves everything else in `package.json`
normally in the same pass.) Once linked this way, the link is recorded in
`package-lock.json`, so a later plain `npm install` (a teammate cloning the
scaffold, CI) doesn't break it. `npm link` only changes *resolution* — the
scaffold still declares the packages normally in `dependencies`, same as a
real registry install would. After editing a package's source, `npm run
build` (or `npm run dev` for a watch build) inside it — linked consumers
resolve through its `dist/`, which isn't rebuilt automatically.

## Switching to a real registry later

Drop the `npm link` steps and `npm install` normally once these are
published — nothing in a scaffolded `package.json` needs to change, since
`npm link` never changes what's declared in `dependencies`, only how it
resolves locally.
