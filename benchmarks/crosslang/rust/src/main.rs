use serde_json::json;
use std::env;
use std::fs;
use std::hint::black_box;
use std::time::{Duration, Instant};

const TOML_VERSION: &str = "1.2.3+spec-1.1.0";
const TOML_EDIT_VERSION: &str = "0.25.21+spec-1.1.0";

fn digest_table(table: &toml::Table) -> u64 {
    let mut acc = table.len() as u64;
    for value in table.values() {
        acc = acc.wrapping_add(match value {
            toml::Value::Table(t) => t.len() as u64,
            toml::Value::Array(a) => a.len() as u64,
            _ => 1,
        });
    }
    acc
}

fn apply_standard_edit(doc: &mut toml_edit::DocumentMut) -> Result<(), String> {
    doc["app"]["version"] = toml_edit::value("2.1.0-patched");
    doc["server"]["port"] = toml_edit::value(9443i64);
    doc["server"]["cache"]["cluster_mode"] = toml_edit::value(true);
    Ok(())
}

fn verify_edit(text: &str) -> Result<(), String> {
    let mut doc: toml_edit::DocumentMut = text.parse().map_err(|e| format!("{e}"))?;
    apply_standard_edit(&mut doc)?;
    let out = doc.to_string();
    let reparsed: toml::Table = toml::from_str(&out).map_err(|e| format!("{e}"))?;
    let ver = reparsed
        .get("app")
        .and_then(|v| v.get("version"))
        .and_then(|v| v.as_str());
    let port = reparsed
        .get("server")
        .and_then(|v| v.get("port"))
        .and_then(|v| v.as_integer());
    let cluster = reparsed
        .get("server")
        .and_then(|v| v.get("cache"))
        .and_then(|v| v.get("cluster_mode"))
        .and_then(|v| v.as_bool());
    if ver != Some("2.1.0-patched") || port != Some(9443) || cluster != Some(true) {
        return Err("edit-write semantic verification failed".to_string());
    }
    if text.contains("# edit-config-marker") && !out.contains("# edit-config-marker") {
        return Err("edit-write comment preservation failed".to_string());
    }
    Ok(())
}

fn measure<F: FnMut() -> Result<u64, String>>(mut op: F) -> Result<(usize, Vec<f64>, u64), String> {
    let mut warm_iters: usize = 0;
    let mut sink: u64 = 0;
    let warm_start = Instant::now();
    loop {
        sink = sink.wrapping_add(black_box(op()?));
        warm_iters += 1;
        if warm_iters >= 3 && warm_start.elapsed() >= Duration::from_secs(1) {
            break;
        }
    }

    let est_us = (warm_start.elapsed().as_secs_f64() * 1e6) / (warm_iters as f64);
    let batch = ((55_000.0 / est_us.max(1.0)).ceil() as usize).max(1);
    let mut samples = Vec::with_capacity(10);
    let mut total_iters: usize = 0;

    for _ in 0..10 {
        let start = Instant::now();
        let mut iters: usize = 0;
        loop {
            for _ in 0..batch {
                sink = sink.wrapping_add(black_box(op()?));
            }
            iters += batch;
            if start.elapsed() >= Duration::from_millis(55) {
                break;
            }
        }
        let elapsed_us = start.elapsed().as_secs_f64() * 1e6;
        samples.push(elapsed_us / (iters as f64));
        total_iters += iters;
    }

    Ok((total_iters, samples, sink))
}

fn main() {
    let args: Vec<String> = env::args().collect();
    if args.len() != 3 {
        eprintln!("Usage: tomlite_crosslang_rust <parse|lossless|edit-write> <file>");
        std::process::exit(2);
    }
    let track = args[1].as_str();
    let file = &args[2];
    let text = fs::read_to_string(file).expect("read TOML input");
    let bytes = text.len();

    let (library, result) = match track {
        "parse" => (
            format!("toml {TOML_VERSION}"),
            measure(|| {
                let table: toml::Table =
                    toml::from_str(black_box(text.as_str())).map_err(|e| format!("{e}"))?;
                Ok(digest_table(&table))
            }),
        ),
        "lossless" => {
            let check_doc: toml_edit::DocumentMut = text.parse().expect("verify lossless parse");
            if check_doc.to_string() != text {
                eprintln!("Rust toml_edit lossless round-trip mismatch");
                std::process::exit(1);
            }
            (
                format!("toml_edit {TOML_EDIT_VERSION}"),
                measure(|| {
                    let doc: toml_edit::DocumentMut =
                        black_box(text.as_str()).parse().map_err(|e| format!("{e}"))?;
                    let rendered = doc.to_string();
                    Ok(rendered.len() as u64)
                }),
            )
        }
        "edit-write" => {
            verify_edit(&text).expect("verify edit-write");
            (
                format!("toml_edit {TOML_EDIT_VERSION}"),
                measure(|| {
                    let mut doc: toml_edit::DocumentMut =
                        black_box(text.as_str()).parse().map_err(|e| format!("{e}"))?;
                    apply_standard_edit(&mut doc)?;
                    let rendered = doc.to_string();
                    Ok(rendered.len() as u64)
                }),
            )
        }
        other => {
            eprintln!("Unknown track: {other}");
            std::process::exit(2);
        }
    };

    let (total_iters, samples, sink) = result.expect("benchmark run");
    let mean_us = samples.iter().sum::<f64>() / (samples.len() as f64);
    let var = samples
        .iter()
        .map(|s| (s - mean_us) * (s - mean_us))
        .sum::<f64>()
        / ((samples.len() - 1) as f64);
    let stdev_us = var.sqrt();
    let throughput_mb_s = (bytes as f64) / mean_us;

    let payload = json!({
        "language": "Rust",
        "library": library,
        "track": track,
        "bytes": bytes,
        "samples": samples.len(),
        "total_iters": total_iters,
        "mean_us": mean_us,
        "stdev_us": stdev_us,
        "throughput_mb_s": throughput_mb_s,
        "sink": sink,
        "samples_us": samples,
        "os": env::consts::OS,
        "architecture": env::consts::ARCH,
    });
    println!("{payload}");
}
