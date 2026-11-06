//! Spike host: loads a NetVue plugin compiled to a WebAssembly component
//! (netvue:plugin/handler) and measures what the NetVue shell would pay.
//!
//!   wasi-plugin-host <component.wasm> [cranelift|pulley]

use std::time::Instant;

use anyhow::Result;
use wasmtime::component::{Component, Linker, ResourceTable};
use wasmtime::{Config, Engine, Store};
use wasmtime_wasi::{WasiCtx, WasiCtxBuilder, WasiCtxView, WasiView};

wasmtime::component::bindgen!({ world: "plugin", path: "../wit/plugin.wit" });

use exports::netvue::plugin::handler::Request;

struct State {
    ctx: WasiCtx,
    table: ResourceTable,
}

impl WasiView for State {
    fn ctx(&mut self) -> WasiCtxView<'_> {
        WasiCtxView { ctx: &mut self.ctx, table: &mut self.table }
    }
}

fn ms(start: Instant) -> f64 {
    start.elapsed().as_secs_f64() * 1000.0
}

fn main() -> Result<()> {
    let args: Vec<String> = std::env::args().collect();
    let path = &args[1];
    let backend = args.get(2).map(String::as_str).unwrap_or("cranelift");

    let mut config = Config::new();
    if backend == "pulley" {
        // The interpreter — what iOS (no JIT allowed) would have to use.
        config.target("pulley64")?;
    }
    let engine = Engine::new(&config)?;

    // 1. Compile (first load) and the cached alternative (precompiled .cwasm).
    let t = Instant::now();
    let component = Component::from_file(&engine, path)?;
    let compile_ms = ms(t);
    let serialized = component.serialize()?;
    let t = Instant::now();
    let component = unsafe { Component::deserialize(&engine, &serialized)? };
    let deserialize_ms = ms(t);

    let mut linker = Linker::<State>::new(&engine);
    wasmtime_wasi::p2::add_to_linker_sync(&mut linker)?;

    // 2. Instantiate (what each plugin costs at app start once compiled).
    let t = Instant::now();
    let mut store = Store::new(&engine, State { ctx: WasiCtxBuilder::new().inherit_stdio().build(), table: ResourceTable::new() });
    let plugin = Plugin::instantiate(&mut store, &component, &linker)?;
    let instantiate_ms = ms(t);
    let handler = plugin.netvue_plugin_handler();

    let t = Instant::now();
    let descriptor = handler.call_describe(&mut store)?;
    let first_call_ms = ms(t);

    let call = |store: &mut Store<State>, method: &str, sub: &str, query: &[(&str, &str)], body: &[u8]| -> Result<String> {
        let req = Request {
            method: method.into(),
            sub_path: sub.into(),
            query: query.iter().map(|(k, v)| (k.to_string(), v.to_string())).collect(),
            body: body.to_vec(),
        };
        Ok(match handler.call_handle(store, &req)? {
            Some(bytes) => String::from_utf8_lossy(&bytes).into_owned(),
            None => "<404>".into(),
        })
    };

    println!("backend        {backend}");
    println!("component      {:.1} MB", std::fs::metadata(path)?.len() as f64 / 1e6);
    println!("compile        {compile_ms:.0} ms   (cached .cwasm {:.1} MB: load {deserialize_ms:.1} ms)", serialized.len() as f64 / 1e6);
    println!("instantiate    {instantiate_ms:.2} ms");
    println!("first call     {first_call_ms:.2} ms");
    println!("describe       {descriptor}");
    println!("current        {}", call(&mut store, "GET", "current", &[("city", "Paris")], b"")?);
    println!("add            {}", call(&mut store, "GET", "add", &[("a", "2"), ("b", "40")], b"")?);
    println!("sum            {}", call(&mut store, "POST", "sum", &[], br#"{"operands":[1,2,3.5]}"#)?);
    println!("sum bad        {}", call(&mut store, "POST", "sum", &[], b"nope")?);
    println!("missing        {}", call(&mut store, "GET", "nope", &[], b"")?);

    for (label, method, sub, query, body) in [
        ("GET current", "GET", "current", vec![("city", "Paris")], &b""[..]),
        ("POST sum", "POST", "sum", vec![], &br#"{"operands":[1,2,3.5]}"#[..]),
    ] {
        let n = 2000;
        let t = Instant::now();
        for _ in 0..n {
            call(&mut store, method, sub, &query, body)?;
        }
        println!("{label:<14} {:.1} us/call ({n} calls)", ms(t) * 1000.0 / n as f64);
    }

    Ok(())
}
