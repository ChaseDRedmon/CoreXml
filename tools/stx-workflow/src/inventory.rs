use crate::{Result, process::save};
use serde_json::json;
use sha2::{Digest, Sha256};
use std::{collections::BTreeMap, fs, path::Path};

fn visit(root: &Path, path: &Path, rows: &mut Vec<serde_json::Value>) -> Result<()> {
    let mut entries = fs::read_dir(path)?.collect::<std::io::Result<Vec<_>>>()?;
    entries.sort_by_key(|e| e.file_name());
    for entry in entries {
        let name = entry.file_name();
        if name == ".git" || name == "target" {
            continue;
        }
        let kind = entry.file_type()?;
        if kind.is_symlink() {
            continue;
        }
        let path = entry.path();
        if kind.is_dir() {
            visit(root, &path, rows)?;
        } else if kind.is_file()
            && path
                .extension()
                .is_some_and(|e| e == "py" || e == "pyw" || e == "pyc" || e == "pyo")
        {
            let relative = path
                .strip_prefix(root)?
                .to_str()
                .ok_or("Non-UTF8 source path")?
                .replace('\\', "/");
            let bytes = fs::read(&path)?;
            let family = if relative.starts_with("artifacts/") {
                "historical-or-unexecuted-producer"
            } else {
                "maintained"
            };
            #[cfg(unix)]
            let mode = {
                use std::os::unix::fs::PermissionsExt;
                Some(fs::metadata(&path)?.permissions().mode() & 0o7777)
            };
            #[cfg(not(unix))]
            let mode: Option<u32> = None;
            rows.push(json!({"path":relative,"bytes":bytes.len(),"sha256":crate::hex_lower(&Sha256::digest(&bytes)),"mode":mode,"classification":family,"kind":if path.extension().is_some_and(|e|e=="pyc"||e=="pyo"){"bytecode"}else{"source"}}));
        }
    }
    Ok(())
}

pub fn run(root: &Path, output: &Path) -> Result<()> {
    let mut rows = Vec::new();
    visit(root, root, &mut rows)?;
    let mut counts = BTreeMap::<String, usize>::new();
    for row in &rows {
        *counts
            .entry(row["classification"].as_str().unwrap().to_owned())
            .or_default() += 1;
    }
    save(
        output,
        &json!({"scope":"Loose Python sources and bytecode in repository; skips .git, Rust target and symlinks; archives not unpacked","total":rows.len(),"counts":counts,"files":rows,"sources_executed":false,"files_deleted":0,"historical_producers_must_not_be_replayed":true}),
    )?;
    println!(
        "Inventoried {} Python files: {}",
        rows.len(),
        output.display()
    );
    Ok(())
}
