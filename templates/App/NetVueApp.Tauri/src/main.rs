// All of this app's Rust: the shell loads NetVueApp.App.Tauri (the .NET app,
// its plugins and NetVue, compiled together by NativeAOT) and serves netvue://
// from it. NETVUE_LOG=1 logs requests; NETVUE_DEV_SERVER=http://localhost:5173
// serves the Vue shell from `npm run dev`, with hot reload.
#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

fn main() {
    netvue_shell::run(tauri::generate_context!(), "NetVueApp.App.Tauri");
}
