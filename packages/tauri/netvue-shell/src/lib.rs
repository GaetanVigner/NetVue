//! Generic Tauri shell for NetVue apps. See README.md.

use std::ffi::c_void;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use serde::Deserialize;
use tauri::http::{Request, Response};
use tauri::{Manager, RunEvent, WebviewUrl, WebviewWindowBuilder, Wry};

/// Mirrors `NetVueFfiRequest` (NetVue.Host.Tauri/NativeExports.cs).
#[repr(C)]
struct FfiRequest {
    method: *const u8,
    method_len: i32,
    path: *const u8,
    path_len: i32,
    query: *const u8,
    query_len: i32,
    body: *const u8,
    body_len: i32,
    /// "Name: value\n" lines.
    headers: *const u8,
    headers_len: i32,
}

/// Mirrors `NetVueFfiResponse`. Every pointer is owned by the library and
/// released with `netvue_free`.
#[repr(C)]
struct FfiResponse {
    status: i32,
    content_type: *mut u8,
    content_type_len: i32,
    headers: *mut u8,
    headers_len: i32,
    body: *mut u8,
    body_len: i32,
}

impl Default for FfiResponse {
    fn default() -> Self {
        FfiResponse {
            status: 500,
            content_type: std::ptr::null_mut(),
            content_type_len: 0,
            headers: std::ptr::null_mut(),
            headers_len: 0,
            body: std::ptr::null_mut(),
            body_len: 0,
        }
    }
}

type StartFn = unsafe extern "C" fn(*const u8, i32) -> i32;
type WindowSpecFn = unsafe extern "C" fn(*mut *mut u8, *mut i32) -> i32;
type HandleFn = unsafe extern "C" fn(*const FfiRequest, *mut FfiResponse) -> i32;
type FreeFn = unsafe extern "C" fn(*mut c_void);
type StopFn = unsafe extern "C" fn() -> i32;

/// The app library and its five entry points.
struct NetVueApp {
    start: StartFn,
    window_spec: WindowSpecFn,
    handle: HandleFn,
    free: FreeFn,
    stop: StopFn,
    // Kept alive for as long as the function pointers above are used.
    _library: libloading::Library,
}

// The entry points are plain C functions over owned buffers; the .NET side is
// thread-safe (each request is independent, shared state is synchronised).
unsafe impl Send for NetVueApp {}
unsafe impl Sync for NetVueApp {}

impl NetVueApp {
    fn load(path: &Path) -> Result<Self, String> {
        unsafe {
            let library = libloading::Library::new(path)
                .map_err(|e| format!("cannot load {}: {e}", path.display()))?;
            macro_rules! entry {
                ($name:literal, $ty:ty) => {
                    *library
                        .get::<$ty>(concat!($name, "\0").as_bytes())
                        .map_err(|e| format!("{} is missing {}: {e}", path.display(), $name))?
                };
            }
            Ok(NetVueApp {
                start: entry!("netvue_start", StartFn),
                window_spec: entry!("netvue_window_spec", WindowSpecFn),
                handle: entry!("netvue_handle", HandleFn),
                free: entry!("netvue_free", FreeFn),
                stop: entry!("netvue_stop", StopFn),
                _library: library,
            })
        }
    }

    fn start(&self, content_root: &Path) -> Result<(), String> {
        let root = content_root.to_string_lossy();
        let status = unsafe { (self.start)(root.as_ptr(), root.len() as i32) };
        if status == 0 { Ok(()) } else { Err(format!("netvue_start returned {status}")) }
    }

    fn window_spec(&self) -> WindowSpec {
        let mut ptr: *mut u8 = std::ptr::null_mut();
        let mut len: i32 = 0;
        let status = unsafe { (self.window_spec)(&mut ptr, &mut len) };
        let bytes = unsafe { self.take(ptr, len) };
        if status != 0 {
            return WindowSpec::default();
        }
        serde_json::from_slice(&bytes).unwrap_or_default()
    }

    fn handle(&self, request: &Request<Vec<u8>>) -> Response<Vec<u8>> {
        let method = request.method().as_str();
        let path = request.uri().path();
        let query = request.uri().query().unwrap_or("");
        let body = request.body();
        let mut header_lines = String::new();
        for (name, value) in request.headers() {
            if let Ok(value) = value.to_str() {
                header_lines.push_str(name.as_str());
                header_lines.push_str(": ");
                header_lines.push_str(value);
                header_lines.push('\n');
            }
        }

        let ffi_request = FfiRequest {
            method: method.as_ptr(),
            method_len: method.len() as i32,
            path: path.as_ptr(),
            path_len: path.len() as i32,
            query: query.as_ptr(),
            query_len: query.len() as i32,
            body: body.as_ptr(),
            body_len: body.len() as i32,
            headers: header_lines.as_ptr(),
            headers_len: header_lines.len() as i32,
        };
        let mut ffi_response = FfiResponse::default();
        unsafe { (self.handle)(&ffi_request, &mut ffi_response) };

        let content_type = unsafe { self.take(ffi_response.content_type, ffi_response.content_type_len) };
        let headers = unsafe { self.take(ffi_response.headers, ffi_response.headers_len) };
        let body = unsafe { self.take(ffi_response.body, ffi_response.body_len) };

        let mut builder = Response::builder().status(ffi_response.status as u16);
        if !content_type.is_empty() {
            builder = builder.header("Content-Type", String::from_utf8_lossy(&content_type).as_ref());
        }
        for line in String::from_utf8_lossy(&headers).lines() {
            if let Some((name, value)) = line.split_once(": ") {
                builder = builder.header(name, value);
            }
        }

        // Nothing in the app answered, and a dev server is running: the
        // request is for the Vue shell itself (index.html, /src/…, /@vite/…),
        // which Vite serves fresh, with hot reload.
        if ffi_response.status == 404 && headers.windows(17).any(|w| w == b"X-NetVue-Unrouted") {
            if let Some(dev_server) = dev_server() {
                return proxy_to_dev_server(&dev_server, method, path, query);
            }
        }

        if std::env::var_os("NETVUE_LOG").is_some() {
            println!("[netvue] {} {}{}{} -> {} ({} bytes)",
                method, path, if query.is_empty() { "" } else { "?" }, query,
                ffi_response.status, body.len());
        }

        builder.body(body).unwrap_or_else(|_| Response::builder().status(500).body(Vec::new()).unwrap())
    }

    fn stop(&self) {
        unsafe { (self.stop)() };
    }

    /// Copies a library-owned buffer out and frees it.
    unsafe fn take(&self, ptr: *mut u8, len: i32) -> Vec<u8> {
        if ptr.is_null() {
            return Vec::new();
        }
        let bytes = std::slice::from_raw_parts(ptr, len.max(0) as usize).to_vec();
        (self.free)(ptr as *mut c_void);
        bytes
    }
}

/// `NETVUE_DEV_SERVER` (e.g. http://localhost:5173), when the Vue shell is
/// being developed with `npm run dev`.
fn dev_server() -> Option<String> {
    std::env::var("NETVUE_DEV_SERVER").ok().filter(|s| !s.is_empty())
}

fn proxy_to_dev_server(dev_server: &str, method: &str, path: &str, query: &str) -> Response<Vec<u8>> {
    let url = format!("{}{}{}{}", dev_server.trim_end_matches('/'), path, if query.is_empty() { "" } else { "?" }, query);
    let result = ureq::request(method, &url).call();
    let response = match result {
        Ok(response) | Err(ureq::Error::Status(_, response)) => response,
        Err(error) => {
            eprintln!("[netvue] dev server {url}: {error}");
            return Response::builder().status(502).body(Vec::new()).unwrap();
        }
    };

    let status = response.status();
    let content_type = response.header("Content-Type").map(str::to_owned);
    let mut body = Vec::new();
    let _ = std::io::Read::read_to_end(&mut response.into_reader(), &mut body);
    if std::env::var_os("NETVUE_LOG").is_some() {
        println!("[netvue] {method} {path} -> dev server {status} ({} bytes)", body.len());
    }

    let mut builder = Response::builder().status(status).header("Cache-Control", "no-store");
    if let Some(content_type) = content_type {
        builder = builder.header("Content-Type", content_type);
    }
    builder.body(body).unwrap_or_else(|_| Response::builder().status(500).body(Vec::new()).unwrap())
}

/// NetVue.Host's WindowSpec, as `netvue_window_spec` serializes it (camelCase).
#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct WindowSpec {
    title: Option<String>,
    width: Option<f64>,
    height: Option<f64>,
    fullscreen: bool,
    chromeless: bool,
    resizable: Option<bool>,
    topmost: bool,
    centered: Option<bool>,
    left: Option<f64>,
    top: Option<f64>,
}

/// Where the app's files live: `NETVUE_CONTENT_ROOT`; else the executable's folder when it holds the app
/// library; else Tauri's resource folder when that one does (`/usr/lib/<product>` beside a Linux package's
/// `/usr/bin`, `<AppDir>/usr/lib/<product>` in an AppImage, where the bundler puts the resources); else the
/// executable's folder.
fn content_root(context: &tauri::Context<Wry>, library: &str) -> PathBuf {
    if let Some(root) = std::env::var_os("NETVUE_CONTENT_ROOT") {
        return PathBuf::from(root);
    }
    let exe_dir = std::env::current_exe()
        .ok()
        .and_then(|exe| exe.parent().map(Path::to_path_buf))
        .unwrap_or_else(|| PathBuf::from("."));
    let resources = tauri::utils::platform::resource_dir(context.package_info(), &tauri::Env::default()).ok();
    choose_content_root(library, exe_dir, resources)
}

/// The first of the executable's folder and the resource folder that holds `library`, else the executable's folder.
fn choose_content_root(library: &str, exe_dir: PathBuf, resources: Option<PathBuf>) -> PathBuf {
    if exe_dir.join(library).is_file() {
        return exe_dir;
    }
    match resources {
        Some(dir) if dir.join(library).is_file() => dir,
        _ => exe_dir,
    }
}

fn library_file_name(name: &str) -> String {
    if cfg!(target_os = "windows") {
        format!("{name}.dll")
    } else if cfg!(target_os = "macos") || cfg!(target_os = "ios") {
        format!("{name}.dylib")
    } else if cfg!(target_os = "android") {
        format!("lib{name}.so")
    } else {
        format!("{name}.so")
    }
}

/// The URL the window opens. Windows (WebView2) and Android only accept
/// http(s) origins for custom protocols, so Tauri serves `netvue://` there as
/// `http://netvue.localhost/`; elsewhere the scheme is used as is.
fn start_url() -> WebviewUrl {
    let url = if cfg!(any(target_os = "windows", target_os = "android")) {
        "http://netvue.localhost/index.html"
    } else {
        "netvue://localhost/index.html"
    };
    WebviewUrl::CustomProtocol(url.parse().expect("valid start URL"))
}

/// A connected screen, in logical pixels: its whole size, and the part the desktop leaves to windows.
struct Screen {
    size: (f64, f64),
    work_area: (f64, f64),
}

/// Room for a window's title bar, and for a taskbar the desktop does not tell about.
const TITLE_BAR: f64 = 40.0;
const TASKBAR: f64 = 48.0;

/// The connected screens; none when the system does not say (the window then keeps the size it asked for).
fn screens(app: &tauri::App<Wry>) -> Vec<Screen> {
    let monitors = app.available_monitors().unwrap_or_default();
    monitors
        .iter()
        .map(|monitor| {
            let scale = monitor.scale_factor();
            let size = monitor.size().to_logical::<f64>(scale);
            let work = monitor.work_area().size.to_logical::<f64>(scale);
            Screen { size: (size.width, size.height), work_area: (work.width, work.height) }
        })
        .collect()
}

/// The size a window opens at: the one asked for, no larger than what fits on the smallest screen. The smallest,
/// because a Wayland desktop picks the window's screen itself and does not say which one beforehand. Wayland does
/// not report taskbars either: a work area as large as its screen leaves room for one.
fn fit_to_screens(asked: (f64, f64), screens: &[Screen], title_bar: bool) -> (f64, f64) {
    screens.iter().filter(|s| s.work_area.0 > 0.0 && s.work_area.1 > 0.0).fold(asked, |(width, height), screen| {
        let taskbar = if screen.work_area.1 >= screen.size.1 { TASKBAR } else { 0.0 };
        let title = if title_bar { TITLE_BAR } else { 0.0 };
        (width.min(screen.work_area.0), height.min(screen.work_area.1 - taskbar - title))
    })
}

/// Under gamescope (Steam's Gaming Mode) a window has the whole screen: no taskbar, no title bar.
fn in_gamescope() -> bool {
    std::env::var("XDG_CURRENT_DESKTOP").is_ok_and(|desktop| desktop.eq_ignore_ascii_case("gamescope"))
}

/// The shell's own endpoint for the page: `POST /__netvue/window/fullscreen/on` (or `/off`) makes the window itself
/// full screen. Unlike the page's Fullscreen API it needs no user gesture, and Escape does not leave it (WebKitGTK
/// takes that key for itself while a page is full screen).
const FULLSCREEN_ENDPOINT: &str = "/__netvue/window/fullscreen/";

/// What a request to [`FULLSCREEN_ENDPOINT`] asks for; `None` for any other request.
fn fullscreen_request(method: &str, path: &str) -> Option<bool> {
    match (method, path.strip_prefix(FULLSCREEN_ENDPOINT)?) {
        ("POST", "on") => Some(true),
        ("POST", "off") => Some(false),
        _ => None,
    }
}

fn set_fullscreen(app: &tauri::AppHandle<Wry>, on: bool) -> Response<Vec<u8>> {
    let done = app.get_webview_window("main").is_some_and(|window| window.set_fullscreen(on).is_ok());
    Response::builder().status(if done { 204 } else { 500 }).body(Vec::new()).unwrap()
}

/// Runs the app. `library_name` is the NativeAOT library's name without
/// extension — the .NET app project's assembly name.
pub fn run(context: tauri::Context<Wry>, library_name: &str) -> ! {
    let library_file = library_file_name(library_name);
    let root = content_root(&context, &library_file);
    let library_path = root.join(&library_file);
    let app = match NetVueApp::load(&library_path) {
        Ok(app) => Arc::new(app),
        Err(error) => fail(&error),
    };
    if let Err(error) = app.start(&root) {
        fail(&error);
    }
    if std::env::var_os("NETVUE_CHECK_LOAD").is_some() {
        println!("[netvue] loaded {}", library_path.display());
        app.stop();
        std::process::exit(0);
    }

    let protocol_app = app.clone();
    let setup_app = app.clone();
    let exit_app = app.clone();

    let built = tauri::Builder::default()
        .register_asynchronous_uri_scheme_protocol("netvue", move |ctx, request, responder| {
            if let Some(on) = fullscreen_request(request.method().as_str(), request.uri().path()) {
                let handle = ctx.app_handle().clone();
                std::thread::spawn(move || responder.respond(set_fullscreen(&handle, on)));
                return;
            }
            // Off the WebView's thread: a plugin endpoint may take its time.
            let app = protocol_app.clone();
            std::thread::spawn(move || responder.respond(app.handle(&request)));
        })
        .setup(move |handle| {
            let spec = setup_app.window_spec();
            let (width, height) = (spec.width.unwrap_or(1024.0), spec.height.unwrap_or(720.0));
            let (width, height) = if spec.fullscreen || in_gamescope() {
                (width, height)
            } else {
                fit_to_screens((width, height), &screens(handle), !spec.chromeless)
            };
            let mut window = WebviewWindowBuilder::new(handle, "main", start_url())
                .title(spec.title.as_deref().unwrap_or("NetVue App"))
                .inner_size(width, height)
                .resizable(spec.resizable.unwrap_or(true))
                .fullscreen(spec.fullscreen)
                .decorations(!spec.chromeless)
                .always_on_top(spec.topmost);
            window = match (spec.left, spec.top) {
                (Some(left), Some(top)) => window.position(left, top),
                _ if spec.centered.unwrap_or(true) => window.center(),
                _ => window,
            };
            window.build()?;
            Ok(())
        })
        .build(context);

    match built {
        Ok(tauri_app) => {
            tauri_app.run(move |_handle, event| {
                if let RunEvent::Exit = event {
                    exit_app.stop();
                }
            });
            std::process::exit(0);
        }
        Err(error) => fail(&format!("Tauri failed to start: {error}")),
    }
}

fn fail(message: &str) -> ! {
    eprintln!("[netvue] {message}");
    std::process::exit(1);
}

#[cfg(test)]
mod tests {
    use super::*;

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(name: &str) -> Self {
            let dir = std::env::temp_dir().join(format!("netvue-shell-{name}-{}", std::process::id()));
            let _ = std::fs::remove_dir_all(&dir);
            std::fs::create_dir_all(dir.join("usr/bin")).unwrap();
            std::fs::create_dir_all(dir.join("usr/lib/My App")).unwrap();
            TempDir(dir)
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }

    #[test]
    fn the_executables_folder_wins_when_it_holds_the_library() {
        let t = TempDir::new("exe");
        let (bin, lib) = (t.0.join("usr/bin"), t.0.join("usr/lib/My App"));
        std::fs::write(bin.join("App.so"), b"").unwrap();
        std::fs::write(lib.join("App.so"), b"").unwrap();
        assert_eq!(choose_content_root("App.so", bin.clone(), Some(lib)), bin);
    }

    #[test]
    fn a_linux_package_finds_it_in_the_resource_folder() {
        let t = TempDir::new("resources");
        let (bin, lib) = (t.0.join("usr/bin"), t.0.join("usr/lib/My App"));
        std::fs::write(lib.join("App.so"), b"").unwrap();
        assert_eq!(choose_content_root("App.so", bin, Some(lib.clone())), lib);
    }

    #[test]
    fn without_the_library_anywhere_the_executables_folder_is_kept() {
        let t = TempDir::new("none");
        let (bin, lib) = (t.0.join("usr/bin"), t.0.join("usr/lib/My App"));
        assert_eq!(choose_content_root("App.so", bin.clone(), Some(lib)), bin);
        assert_eq!(choose_content_root("App.so", bin.clone(), None), bin);
    }

    #[test]
    fn only_a_post_to_its_endpoint_changes_full_screen() {
        assert_eq!(fullscreen_request("POST", "/__netvue/window/fullscreen/on"), Some(true));
        assert_eq!(fullscreen_request("POST", "/__netvue/window/fullscreen/off"), Some(false));
        assert_eq!(fullscreen_request("GET", "/__netvue/window/fullscreen/on"), None);
        assert_eq!(fullscreen_request("POST", "/__netvue/window/fullscreen/"), None);
        assert_eq!(fullscreen_request("POST", "/api/launcher/options"), None);
    }

    fn screen(size: (f64, f64), work_area: (f64, f64)) -> Screen {
        Screen { size, work_area }
    }

    #[test]
    fn a_window_that_fits_keeps_its_size() {
        let screens = [screen((2560.0, 1440.0), (2560.0, 1392.0)), screen((1920.0, 1080.0), (1920.0, 1032.0))];
        assert_eq!(fit_to_screens((1280.0, 800.0), &screens, true), (1280.0, 800.0));
        assert_eq!(fit_to_screens((1280.0, 800.0), &[], true), (1280.0, 800.0));
    }

    #[test]
    fn a_window_as_large_as_the_screen_leaves_room_for_the_taskbar_and_title_bar() {
        // A Steam Deck's own screen beside a larger one, on Wayland: no taskbar reported.
        let deck = screen((1280.0, 800.0), (1280.0, 800.0));
        let tv = screen((1920.0, 1080.0), (1920.0, 1080.0));
        assert_eq!(fit_to_screens((1280.0, 800.0), &[tv, deck], true), (1280.0, 712.0));
    }

    #[test]
    fn a_reported_taskbar_is_counted_once_and_a_scaled_screen_is_smaller() {
        let reported = screen((1280.0, 800.0), (1280.0, 756.0));
        assert_eq!(fit_to_screens((1280.0, 800.0), &[reported], true), (1280.0, 716.0));
        let scaled = screen((1024.0, 640.0), (1024.0, 596.0));
        assert_eq!(fit_to_screens((1280.0, 800.0), &[scaled], false), (1024.0, 596.0));
    }

    #[test]
    fn a_folder_named_like_the_library_is_not_it() {
        let t = TempDir::new("dir");
        let (bin, lib) = (t.0.join("usr/bin"), t.0.join("usr/lib/My App"));
        std::fs::create_dir_all(bin.join("App.so")).unwrap();
        std::fs::write(lib.join("App.so"), b"").unwrap();
        assert_eq!(choose_content_root("App.so", bin, Some(lib.clone())), lib);
    }
}
