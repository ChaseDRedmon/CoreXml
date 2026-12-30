use crate::Result;
use sha2::{Digest, Sha256};
use std::{
    collections::HashSet,
    fs::{self, OpenOptions},
    io::{Cursor, Read, Write},
    path::{Path, PathBuf},
    process::Command,
};
use zip::ZipArchive;

const URL: &str = "https://www.w3.org/XML/Test/xmlts20130923.zip";
const SHA256: &str = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";

pub(crate) fn safe_name(name: &str) -> Result<PathBuf> {
    if name.is_empty()
        || name.starts_with('/')
        || name.contains(['\\', ':', '\0'])
        || name.split('/').any(|part| part == "..")
    {
        return Err(format!("Unsafe archive path: {name}").into());
    }
    let parts: PathBuf = name
        .split('/')
        .filter(|s| !s.is_empty() && *s != ".")
        .collect();
    if parts.as_os_str().is_empty() {
        return Err(format!("Unsafe archive path: {name}").into());
    }
    Ok(parts)
}

fn require_new(path: &Path) -> Result<()> {
    match fs::symlink_metadata(path) {
        Ok(_) => Err(format!(
            "Path already exists; no files overwritten: {}",
            path.display()
        )
        .into()),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(()),
        Err(error) => Err(error.into()),
    }
}

fn archive_path(path: &Path, corpus: &Path) -> Result<PathBuf> {
    if !path.is_absolute() {
        return Err("--keep-archive requires an absolute new file path".into());
    }
    require_new(path)?;
    let name = path.file_name().ok_or("Archive path must name a file")?;
    // Resolve existing parent symlinks and '..' before checking corpus containment.
    let resolved = path
        .parent()
        .ok_or("Archive path needs a parent")?
        .canonicalize()?
        .join(name);
    let corpus = if corpus.try_exists()? {
        corpus.canonicalize()?
    } else {
        corpus
            .parent()
            .ok_or("Corpus path needs a parent")?
            .canonicalize()?
            .join(corpus.file_name().ok_or("Corpus path needs a name")?)
    };
    if resolved.starts_with(&corpus) {
        return Err("Archive must be outside the corpus directory".into());
    }
    require_new(&resolved)?;
    Ok(resolved)
}

pub(crate) fn extract(bytes: Vec<u8>, destination: &Path, expected: &str) -> Result<()> {
    extract_with_archive(bytes, destination, expected, None)
}

pub(crate) fn extract_with_archive(
    bytes: Vec<u8>,
    destination: &Path,
    expected: &str,
    keep_archive: Option<&Path>,
) -> Result<()> {
    let keep_archive = keep_archive
        .map(|path| {
            archive_path(
                path,
                destination.parent().ok_or("Destination needs a parent")?,
            )
        })
        .transpose()?;
    if destination.try_exists()? {
        return Err(format!(
            "Destination already exists; no files overwritten: {}",
            destination.display()
        )
        .into());
    }
    require_new(destination)?;
    if bytes.len() > 20_000_000 || crate::hex_lower(&Sha256::digest(&bytes)) != expected {
        return Err("Archive digest mismatch; nothing extracted.".into());
    }
    let mut archive = ZipArchive::new(Cursor::new(&bytes))?;
    crate::zip_guard::unique(&bytes, &mut archive)?;
    let mut total = 0u64;
    let mut names = HashSet::new();
    for i in 0..archive.len() {
        let entry = archive.by_index(i)?;
        let name = safe_name(&entry.name()?)?;
        if !names.insert(name) {
            return Err("Archive contains duplicate normalized paths".into());
        }
        total = total
            .checked_add(entry.size())
            .ok_or("Archive size overflow")?;
        if total > 100_000_000 {
            return Err("Archive exceeds extraction limit.".into());
        }
        if entry.unix_mode().is_some_and(|m| m & 0o170000 == 0o120000) {
            return Err("Archive contains a symbolic link.".into());
        }
    }
    // A new destination, checked names and exclusive files; not a race-proof filesystem sandbox.
    if let Some(parent) = destination.parent() {
        fs::create_dir_all(parent)?;
    }
    fs::create_dir(destination)?;
    let mut actual = 0u64;
    for i in 0..archive.len() {
        let mut entry = archive.by_index(i)?;
        let path = destination.join(safe_name(&entry.name()?)?);
        if entry.is_dir() {
            fs::create_dir_all(path)?;
            continue;
        }
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent)?;
        }
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&path)?;
        let mut buffer = [0u8; 32 * 1024];
        loop {
            let n = entry.read(&mut buffer)?;
            if n == 0 {
                break;
            }
            actual = actual
                .checked_add(n as u64)
                .ok_or("Archive size overflow")?;
            if actual > 100_000_000 {
                return Err("Archive exceeds extraction limit.".into());
            }
            file.write_all(&buffer[..n])?;
        }
    }
    // Retain the same authenticated response, only after extraction succeeds.
    if let Some(path) = keep_archive {
        let mut file = OpenOptions::new().write(true).create_new(true).open(path)?;
        file.write_all(&bytes)?;
        file.flush()?;
    }
    Ok(())
}

pub fn run(root: &Path, args: &[String]) -> Result<()> {
    if args == ["--self-test"] {
        assert_eq!(
            safe_name("xmlconf/test.xml")?,
            PathBuf::from("xmlconf/test.xml")
        );
        for name in ["../x", "/x", "a/../../x", "C:/x", "a\\b", "", "."] {
            assert!(safe_name(name).is_err());
        }
        println!("archive path checks passed");
        return Ok(());
    }
    let keep_archive = match args {
        [] => None,
        [flag, path] if flag == "--keep-archive" => {
            Some(archive_path(Path::new(path), &root.join("corpus"))?)
        }
        _ => {
            return Err(
                "usage: fetch-conformance [--self-test | --keep-archive ABSOLUTE_NEW_FILE]".into(),
            );
        }
    };
    let destination = root.join("corpus/w3c-20130923");
    if destination.try_exists()? {
        return Err(format!(
            "Destination already exists; no files overwritten: {}",
            destination.display()
        )
        .into());
    }
    require_new(&destination)?;
    // Use the installed platform HTTP client; digest and extraction validation stay in Rust.
    let result = Command::new("curl")
        .args([
            "--fail",
            "--location",
            "--silent",
            "--show-error",
            "--max-time",
            "30",
            "--max-filesize",
            "20000000",
            URL,
        ])
        .output()?;
    if !result.status.success() {
        return Err(format!(
            "Corpus download failed: {}",
            String::from_utf8_lossy(&result.stderr)
        )
        .into());
    }
    match keep_archive.as_deref() {
        Some(path) => extract_with_archive(result.stdout, &destination, SHA256, Some(path))?,
        None => extract(result.stdout, &destination, SHA256)?,
    }
    println!(
        "Local corpus: {}\nContributors retain their notices. Corpus excluded from git; see docs/CONFORMANCE.md.",
        destination.display()
    );
    Ok(())
}
