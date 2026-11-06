// The whole of this app's Rust: everything else is C# and Vue. The shell
// loads NetVueTemplate.Demo.App.Tauri.dll (the .NET app, its plugins and
// NetVue, compiled together by NativeAOT) and serves netvue:// from it.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

fn main() {
    netvue_shell::run(tauri::generate_context!(), "NetVueTemplate.Demo.App.Tauri");
}
