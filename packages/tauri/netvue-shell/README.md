# netvue-shell

The Rust half of a NetVue app running on [Tauri](https://tauri.app). Generic:
an app never edits it. All an app's own Rust is three lines:

```rust
fn main() {
    netvue_shell::run(tauri::generate_context!(), "MyApp.App.Tauri");
}
```

What it does, in order:

1. Loads `MyApp.App.Tauri.dll` / `.so` / `.dylib` — the app, its plugins and
   NetVue compiled together by NativeAOT (see `NetVue.Host.Tauri`) — from
   `NETVUE_CONTENT_ROOT` when set, else from the folder holding the
   executable, else from Tauri's resource folder: where a Linux `.deb` or
   AppImage puts the bundle's resources (`usr/lib/<product>`, beside the
   executable's `usr/bin`). That folder is the app's content root.
2. Calls `netvue_start(contentRoot)`: the engine starts composing plugins in
   the background.
3. Reads `netvue_window_spec()` (the app's `Window.json` plus `ConfigureWindow`)
   and opens the window on `netvue://localhost/index.html` — served as
   `http://netvue.localhost/` on Windows and Android, where the WebView needs
   an http(s) origin.
   The size is a wish: the window opens no larger than what the smallest connected
   screen leaves beside a title bar and a taskbar (not in fullscreen, nor under
   gamescope, where it has the whole screen).
4. Hands every request on that protocol to `netvue_handle` on a worker thread:
   the engine's routes, then the app's static files, then 404.
   One path is the shell's own: `POST /__netvue/window/fullscreen/on` (or `/off`)
   makes the window itself full screen, and answers 204. No user gesture needed,
   and Escape does not leave it, unlike the page's Fullscreen API.
5. Calls `netvue_stop()` on exit, so background services finish what they
   were writing.

`NETVUE_LOG=1` prints every request and its status.
`NETVUE_CHECK_LOAD=1` loads and starts the library, prints
`[netvue] loaded <path>`, stops it and exits 0 before any window: a package's
start check that needs no display.

The C ABI is defined in `packages/dotnet/NetVue.Host.Tauri/NativeExports.cs`;
`FfiRequest`/`FfiResponse` below mirror its two structs field for field.

Mobile: Android loads `lib<name>.so` from the APK the same way; iOS needs the
library linked statically (NativeAOT emits a `.a` for `ios-arm64`), which this
crate does not do yet.
