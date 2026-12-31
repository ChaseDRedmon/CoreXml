//! Local evidence relocation only. Historical programs are never imported or executed.
use crate::{Result, process::save};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::HashSet,
    fs::{self, OpenOptions},
    io::{Read, Write},
    path::{Component, Path, PathBuf},
};
use zip::{ZipArchive, ZipWriter, write::SimpleFileOptions};

fn rows(root: &Path, inventory: &Path) -> Result<Vec<Value>> {
    let value: Value = serde_json::from_slice(&fs::read(inventory)?)?;
    let rows = value["files"]
        .as_array()
        .ok_or("Inventory requires a files array")?
        .clone();
    if value["total"].as_u64() != Some(rows.len() as u64) {
        return Err("Inventory count mismatch".into());
    }
    let mut unique = HashSet::new();
    for row in &rows {
        let relative = row["path"].as_str().ok_or("Missing inventory path")?;
        let path = Path::new(relative);
        if path.as_os_str().is_empty()
            || path
                .components()
                .any(|p| !matches!(p, Component::Normal(_)))
            || !path
                .extension()
                .is_some_and(|e| e == "py" || e == "pyw" || e == "pyc" || e == "pyo")
            || !unique.insert(relative)
        {
            return Err(format!("Unsafe or duplicate inventory path: {relative}").into());
        }
        let mut current = root.to_path_buf();
        for part in path.components() {
            current.push(part);
            if fs::symlink_metadata(&current)?.file_type().is_symlink() {
                return Err("Inventory path traverses a symlink".into());
            }
        }
        if !fs::metadata(current)?.is_file() {
            return Err("Inventory entry is not a regular file".into());
        }
    }
    Ok(rows)
}
fn equal(bytes: &[u8], row: &Value) -> bool {
    row["bytes"].as_u64() == Some(bytes.len() as u64)
        && row["sha256"] == crate::hex_lower(&Sha256::digest(bytes))
}

pub fn archive(root: &Path, inventory: &Path, destination: &Path) -> Result<()> {
    let rows = rows(root, inventory)?;
    // Validate the entire declared inventory before creating any archive.
    for row in &rows {
        if !equal(&fs::read(root.join(row["path"].as_str().unwrap()))?, row) {
            return Err("Source drift before archive".into());
        }
    }
    let file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(destination)?;
    let mut writer = ZipWriter::new(file);
    for row in &rows {
        let relative = row["path"].as_str().unwrap();
        let bytes = fs::read(root.join(relative))?;
        if !equal(&bytes, row) {
            return Err("Source drift during archive; retain incomplete archive".into());
        }
        let options = SimpleFileOptions::default()
            .compression_method(zip::CompressionMethod::Deflated)
            .unix_permissions(row["mode"].as_u64().unwrap_or(0o644) as u32);
        writer.start_file(relative, options)?;
        writer.write_all(&bytes)?;
    }
    writer.finish()?.sync_all()?;
    validate(root, inventory, destination)?;
    println!(
        "Archived and read back {} sources: {}",
        rows.len(),
        destination.display()
    );
    Ok(())
}

pub fn validate(root: &Path, inventory: &Path, archive: &Path) -> Result<Vec<Value>> {
    let rows = rows(root, inventory)?;
    let archive_bytes = fs::read(archive)?;
    let mut zip = ZipArchive::new(std::io::Cursor::new(&archive_bytes))?;
    crate::zip_guard::unique(&archive_bytes, &mut zip)?;
    if zip.len() != rows.len() {
        return Err("Archive entry count mismatch".into());
    }
    let mut seen = HashSet::new();
    for i in 0..zip.len() {
        let name = zip.by_index(i)?.name()?.into_owned();
        if !seen.insert(name) {
            return Err("Duplicate archive entry".into());
        }
    }
    for row in &rows {
        let mut file = zip.by_name(row["path"].as_str().unwrap())?;
        let mut bytes = Vec::new();
        file.read_to_end(&mut bytes)?; // Native CRC validation as well as SHA-256.
        if !equal(&bytes, row) || !equal(&fs::read(root.join(row["path"].as_str().unwrap()))?, row)
        {
            return Err("Archive or loose source drift".into());
        }
        if let Some(mode) = row["mode"].as_u64() {
            if file.unix_mode().map(|m| m & 0o7777) != Some(mode as u32) {
                return Err("Archive mode mismatch".into());
            }
        }
    }
    Ok(rows)
}

pub fn remove(root: &Path, inventory: &Path, archive: &Path, receipt: &Path) -> Result<()> {
    let rows = validate(root, inventory, archive)?;
    let completed = receipt.with_extension("completed.json");
    let resolved = |p: &Path| -> Result<PathBuf> {
        let parent = p
            .parent()
            .filter(|p| !p.as_os_str().is_empty())
            .unwrap_or(Path::new("."));
        Ok(parent
            .canonicalize()?
            .join(p.file_name().ok_or("Missing receipt filename")?))
    };
    let mut protected = vec![inventory.canonicalize()?, archive.canonicalize()?];
    for row in &rows {
        protected.push(root.join(row["path"].as_str().unwrap()).canonicalize()?);
    }
    let attempt_path = resolved(receipt)?;
    let terminal_path = resolved(&completed)?;
    if attempt_path == terminal_path
        || protected.contains(&attempt_path)
        || protected.contains(&terminal_path)
    {
        return Err("Cleanup receipts must not alias protected inputs or targets".into());
    }
    // Reserve BOTH destinations before deletion. A pending terminal is explicitly not success.
    let mut terminal = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&terminal_path)?;
    serde_json::to_writer_pretty(&mut terminal, &json!({"status":"PENDING_NOT_COMPLETED"}))?;
    terminal.write_all(b"\n")?;
    terminal.sync_all()?;
    save(
        &attempt_path,
        &json!({"status":"STARTED_EXACT_ARCHIVED_SOURCE_CLEANUP","inventory":inventory,"archive":archive,"archive_sha256":crate::hex_lower(&Sha256::digest(fs::read(archive)?)),"files":rows,"historical_programs_executed":false,"automatic_retry":false}),
    )?;
    for row in &rows {
        let path: PathBuf = root.join(row["path"].as_str().unwrap());
        if !equal(&fs::read(&path)?, row) {
            return Err("Source drift during cleanup; stop, never retry the attempt".into());
        }
        fs::remove_file(path)?;
    }
    use std::io::{Seek, SeekFrom};
    terminal.seek(SeekFrom::Start(0))?;
    terminal.set_len(0)?;
    serde_json::to_writer_pretty(
        &mut terminal,
        &json!({"status":"EXACT_ARCHIVED_PYTHON_SOURCES_REMOVED","files_removed":rows.len(),"inventory":inventory,"archive":archive,"historical_programs_executed":false,"limits":"Trusted stable local filesystem; no race-proof sandbox or crash-atomic cleanup"}),
    )?;
    terminal.write_all(b"\n")?;
    terminal.sync_all()?;
    println!(
        "Removed {} individually validated archived sources",
        rows.len()
    );
    Ok(())
}
