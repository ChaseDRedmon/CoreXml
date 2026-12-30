use crate::*;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    fs,
    io::{Cursor, Write},
    path::PathBuf,
    sync::atomic::{AtomicU64, Ordering},
};
use zip::{ZipArchive, ZipWriter, write::SimpleFileOptions};

pub(crate) fn dir(label: &str) -> PathBuf {
    static NEXT: AtomicU64 = AtomicU64::new(0);
    let path = std::env::temp_dir().join(format!(
        "stx-rust-test-{}-{}-{label}",
        std::process::id(),
        NEXT.fetch_add(1, Ordering::Relaxed)
    ));
    fs::create_dir(&path).unwrap();
    path
}
fn zip_files(names: &[&str]) -> Vec<u8> {
    let mut writer = ZipWriter::new(Cursor::new(Vec::new()));
    for name in names {
        writer
            .start_file(*name, SimpleFileOptions::default())
            .unwrap();
        writer.write_all(b"fixture").unwrap();
    }
    writer.finish().unwrap().into_inner()
}
fn u16le(bytes: &[u8], p: usize) -> usize {
    u16::from_le_bytes(bytes[p..p + 2].try_into().unwrap()) as usize
}
fn u32le(bytes: &[u8], p: usize) -> usize {
    u32::from_le_bytes(bytes[p..p + 4].try_into().unwrap()) as usize
}
fn duplicate_second(bytes: &mut [u8]) {
    let end = bytes.len() - 22;
    let first = u32le(bytes, end + 16);
    let second =
        first + 46 + u16le(bytes, first + 28) + u16le(bytes, first + 30) + u16le(bytes, first + 32);
    bytes[second + 46] = b'a';
}
fn size_only_zip64(mut bytes: Vec<u8>, duplicate: bool) -> Vec<u8> {
    if duplicate {
        duplicate_second(&mut bytes);
    }
    let mut end = bytes.split_off(bytes.len() - 22);
    let offset = u32le(&end, 16) as u64;
    let size = u32le(&end, 12) as u64;
    let record = bytes.len() as u64;
    bytes.extend(b"PK\x06\x06");
    bytes.extend(44u64.to_le_bytes());
    bytes.extend(45u16.to_le_bytes());
    bytes.extend(45u16.to_le_bytes());
    bytes.extend(0u32.to_le_bytes());
    bytes.extend(0u32.to_le_bytes());
    bytes.extend(2u64.to_le_bytes());
    bytes.extend(2u64.to_le_bytes());
    bytes.extend(size.to_le_bytes());
    bytes.extend(offset.to_le_bytes());
    bytes.extend(b"PK\x06\x07");
    bytes.extend(0u32.to_le_bytes());
    bytes.extend(record.to_le_bytes());
    bytes.extend(1u32.to_le_bytes());
    let ordinary = if duplicate { 1u16 } else { 2u16 };
    end[8..10].copy_from_slice(&ordinary.to_le_bytes());
    end[10..12].copy_from_slice(&ordinary.to_le_bytes());
    end[12..16].copy_from_slice(&u32::MAX.to_le_bytes());
    bytes.extend(end);
    bytes
}
#[test]
fn zip_duplicate_and_size_only_zip64_regression() {
    let original = zip_files(&["a", "b"]);
    let mut good = ZipArchive::new(Cursor::new(&original)).unwrap();
    crate::zip_guard::unique(&original, &mut good).unwrap();
    let mut duplicate = original.clone();
    duplicate_second(&mut duplicate);
    let mut hidden = ZipArchive::new(Cursor::new(&duplicate)).unwrap();
    assert_eq!(hidden.len(), 1);
    assert!(crate::zip_guard::unique(&duplicate, &mut hidden).is_err());
    for duplicate in [false, true] {
        let bytes = size_only_zip64(original.clone(), duplicate);
        let mut zip = ZipArchive::new(Cursor::new(&bytes)).unwrap();
        assert_eq!(zip.len(), if duplicate { 1 } else { 2 });
        assert_eq!(
            crate::zip_guard::unique(&bytes, &mut zip).is_ok(),
            !duplicate
        );
    }
    for length in 0..22 {
        let bad = vec![0; length];
        assert!(ZipArchive::new(Cursor::new(&bad)).is_err());
    }
}
#[test]
fn corpus_rejects_local_central_name_mismatch_before_creating_destination() {
    let root = dir("zip-header-mismatch");
    let mut bytes = zip_files(&["xmlconf/safe.txt"]);
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    corpus::extract(bytes.clone(), &root.join("valid"), &digest).unwrap();
    assert_eq!(
        fs::read(root.join("valid/xmlconf/safe.txt")).unwrap(),
        b"fixture"
    );
    assert_eq!(&bytes[..4], b"PK\x03\x04");
    let length = u16le(&bytes, 26);
    assert_eq!(length, b"xmlconf/evil.txt".len());
    // Change only the local name. The central directory still advertises safe.txt.
    bytes[30..30 + length].copy_from_slice(b"xmlconf/evil.txt");
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    let destination = root.join("rejected");
    let error = corpus::extract(bytes, &destination, &digest).unwrap_err();
    assert!(
        error.to_string().contains("header inconsistency"),
        "{error}"
    );
    assert!(!destination.exists());
}

#[test]
fn corpus_rejects_nul_names_before_creating_destination() {
    let mut bytes = zip_files(&["xmlconf/safe.txt"]);
    let central = u32le(&bytes, bytes.len() - 22 + 16);
    // Both headers agree, but the decoded name must not be truncated at a NUL.
    bytes[30 + 8] = 0;
    bytes[central + 46 + 8] = 0;
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    let destination = dir("zip-nul-name").join("rejected");
    let error = corpus::extract(bytes, &destination, &digest).unwrap_err();
    let message = error.to_string();
    assert!(
        message.contains("Unsafe archive path") || message.contains("filename contains null byte"),
        "{message}"
    );
    assert!(!destination.exists());
}

#[test]
fn corpus_valid_digest_safe_paths_and_no_overwrite() {
    for name in [
        "../bad",
        "/bad",
        "a/../../b",
        "C:/x",
        "a\\b",
        "",
        ".",
        "a\0b",
    ] {
        assert!(corpus::safe_name(name).is_err());
    }
    let root = dir("corpus");
    let bytes = zip_files(&["xmlconf/test.xml"]);
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    assert!(corpus::extract(bytes.clone(), &root.join("bad-digest"), "wrong").is_err());
    assert!(!root.join("bad-digest").exists());
    corpus::extract(bytes.clone(), &root.join("corpus"), &digest).unwrap();
    assert_eq!(
        fs::read(root.join("corpus/xmlconf/test.xml")).unwrap(),
        b"fixture"
    );
    assert!(corpus::extract(bytes, &root.join("corpus"), &digest).is_err());
    let unsafe_zip = zip_files(&["../escape"]);
    let hash = crate::hex_lower(&Sha256::digest(&unsafe_zip));
    assert!(corpus::extract(unsafe_zip, &root.join("unsafe"), &hash).is_err());
    assert!(!root.join("unsafe").exists());
}
#[test]
fn corpus_keep_archive_preserves_authenticated_bytes_and_opt_out() {
    let root = dir("keep-corpus-archive");
    let corpus = root.join("corpus");
    fs::create_dir(&corpus).unwrap();
    let bytes = zip_files(&["xmlconf/test.xml"]);
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    let archive = root.join("original.zip");
    corpus::extract_with_archive(bytes.clone(), &corpus.join("kept"), &digest, Some(&archive))
        .unwrap();
    assert_eq!(fs::read(&archive).unwrap(), bytes);
    assert_eq!(
        fs::read(corpus.join("kept/xmlconf/test.xml")).unwrap(),
        b"fixture"
    );
    corpus::extract(bytes, &corpus.join("default"), &digest).unwrap();
    assert_eq!(fs::read_dir(&root).unwrap().count(), 2);
}

#[test]
fn corpus_keep_archive_rejects_digest_paths_and_collisions() {
    let root = dir("keep-corpus-rejections");
    let corpus = root.join("corpus");
    fs::create_dir(&corpus).unwrap();
    let bytes = zip_files(&["xmlconf/test.xml"]);
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    let archive = root.join("original.zip");
    let destination = corpus.join("new");
    assert!(
        corpus::extract_with_archive(bytes.clone(), &destination, "wrong", Some(&archive)).is_err()
    );
    assert!(!archive.exists());
    assert!(!destination.exists());
    for path in [PathBuf::from("relative.zip"), corpus.join("inside.zip")] {
        assert!(
            corpus::extract_with_archive(bytes.clone(), &destination, &digest, Some(&path))
                .is_err()
        );
        assert!(!destination.exists());
    }
    fs::write(&archive, b"sentinel").unwrap();
    assert!(
        corpus::extract_with_archive(bytes.clone(), &destination, &digest, Some(&archive)).is_err()
    );
    assert_eq!(fs::read(&archive).unwrap(), b"sentinel");
    assert!(!destination.exists());
    // These run calls must stop at preflight, without invoking the HTTP client.
    assert!(
        corpus::run(
            &root,
            &["--keep-archive".into(), archive.to_str().unwrap().into()]
        )
        .is_err()
    );
    fs::create_dir(corpus.join("w3c-20130923")).unwrap();
    let new_archive = root.join("new.zip");
    assert!(
        corpus::run(
            &root,
            &[
                "--keep-archive".into(),
                new_archive.to_str().unwrap().into()
            ]
        )
        .is_err()
    );
    assert!(!new_archive.exists());
    let unsafe_bytes = zip_files(&["../escape"]);
    let unsafe_digest = crate::hex_lower(&Sha256::digest(&unsafe_bytes));
    assert!(
        corpus::extract_with_archive(
            unsafe_bytes,
            &destination,
            &unsafe_digest,
            Some(&new_archive)
        )
        .is_err()
    );
    assert!(!new_archive.exists());
    assert!(!destination.exists());
}

#[cfg(unix)]
#[test]
fn corpus_keep_archive_rejects_symlink_aliases_and_dangling_collisions() {
    use std::os::unix::fs::symlink;
    let root = dir("keep-corpus-symlinks");
    let corpus = root.join("corpus");
    fs::create_dir(&corpus).unwrap();
    let alias = root.join("alias");
    symlink(&corpus, &alias).unwrap();
    let bytes = zip_files(&["xmlconf/test.xml"]);
    let digest = crate::hex_lower(&Sha256::digest(&bytes));
    let destination = corpus.join("new");
    assert!(
        corpus::extract_with_archive(
            bytes.clone(),
            &destination,
            &digest,
            Some(&alias.join("inside.zip"))
        )
        .is_err()
    );
    assert!(!destination.exists());
    let archive = root.join("dangling.zip");
    symlink(root.join("absent"), &archive).unwrap();
    assert!(
        corpus::extract_with_archive(bytes.clone(), &destination, &digest, Some(&archive)).is_err()
    );
    assert!(!destination.exists());
    symlink(root.join("absent-destination"), &destination).unwrap();
    let new_archive = root.join("new.zip");
    assert!(
        corpus::extract_with_archive(bytes, &destination, &digest, Some(&new_archive)).is_err()
    );
    assert!(!new_archive.exists());
    assert!(
        fs::symlink_metadata(destination)
            .unwrap()
            .file_type()
            .is_symlink()
    );
}

#[test]
fn archive_exact_sources_and_reserved_terminal_before_cleanup() {
    let root = dir("archive");
    fs::write(root.join("a.py"), b"not executed\n").unwrap();
    fs::write(root.join("b.py"), b"also not executed\n").unwrap();
    let inventory = root.join("inventory.json");
    crate::inventory::run(&root, &inventory).unwrap();
    let archive = root.join("sources.zip");
    crate::archive::archive(&root, &inventory, &archive).unwrap();
    assert_eq!(
        crate::archive::validate(&root, &inventory, &archive)
            .unwrap()
            .len(),
        2
    );
    let receipt = root.join("cleanup.json");
    fs::create_dir(root.join("cleanup.completed.json")).unwrap();
    assert!(crate::archive::remove(&root, &inventory, &archive, &receipt).is_err());
    assert!(root.join("a.py").exists() && root.join("b.py").exists());
    assert!(!receipt.exists());
    let receipt = root.join("approved-cleanup.json");
    crate::archive::remove(&root, &inventory, &archive, &receipt).unwrap();
    assert!(!root.join("a.py").exists() && !root.join("b.py").exists());
    let done: Value =
        serde_json::from_slice(&fs::read(root.join("approved-cleanup.completed.json")).unwrap())
            .unwrap();
    assert_eq!(done["files_removed"], 2);
    assert!(crate::archive::remove(&root, &inventory, &archive, &receipt).is_err());
}
#[test]
fn archive_rejects_source_drift_symlinks_and_target_aliases() {
    let root = dir("drift");
    fs::write(root.join("a.py"), b"original").unwrap();
    let inventory = root.join("inventory.json");
    crate::inventory::run(&root, &inventory).unwrap();
    let archive = root.join("archive.zip");
    crate::archive::archive(&root, &inventory, &archive).unwrap();
    assert!(crate::archive::remove(&root, &inventory, &archive, &inventory).is_err());
    assert!(root.join("a.py").exists());
    fs::write(root.join("a.py"), b"changed").unwrap();
    assert!(
        crate::archive::remove(&root, &inventory, &archive, &root.join("cleanup.json")).is_err()
    );
    #[cfg(unix)]
    {
        std::os::unix::fs::symlink(root.join("a.py"), root.join("link.py")).unwrap();
        let listing = root.join("second.json");
        crate::inventory::run(&root, &listing).unwrap();
        let data: Value = serde_json::from_slice(&fs::read(listing).unwrap()).unwrap();
        assert_eq!(data["total"], 1);
    }
}
#[test]
#[cfg(unix)]
fn capture_retains_raw_before_decode_spawn_failure_and_collision() {
    let root = dir("raw");
    let command = vec![
        "/bin/sh".into(),
        "-c".into(),
        "printf '\\377'; printf err >&2; exit 17".into(),
    ];
    let result = process::capture(&root, &root, "bad-utf8", &command, 5).unwrap();
    assert_eq!(result.exit_code, Some(17));
    assert!(!result.timed_out);
    assert!(result.duration_seconds < 5.0);
    assert_eq!(fs::read(&result.stdout).unwrap(), vec![255]);
    assert_eq!(fs::read(&result.stderr).unwrap(), b"err");
    assert!(String::from_utf8(fs::read(&result.stdout).unwrap()).is_err());
    let terminal: Value =
        serde_json::from_slice(&fs::read(root.join("bad-utf8-exit.json")).unwrap()).unwrap();
    assert_eq!(terminal["streams_complete"], true);
    assert_eq!(terminal["exit_code"], 17);
    assert!(process::capture(&root, &root, "bad-utf8", &command, 5).is_err());
    assert!(
        process::capture(
            &root,
            &root,
            "spawn",
            &["/stx-nonexistent-command".into()],
            5
        )
        .is_err()
    );
    let terminal: Value =
        serde_json::from_slice(&fs::read(root.join("spawn-exit.json")).unwrap()).unwrap();
    assert_eq!(terminal["stdout_kind"], "NoneType");
    assert!(terminal["exit_code"].is_null());
    assert!(process::capture(&root, &root, "../unsafe", &command, 5).is_err());
    assert!(process::capture(&root, &root, "zero-timeout", &command, 0).is_err());
}
#[test]
#[cfg(unix)]
fn capture_stops_inherited_writers_after_zero_nonzero_and_timeout() {
    let root = dir("groups");
    for (label, exit, hang) in [
        ("zero", 0, false),
        ("nonzero", 17, false),
        ("timeout", 0, true),
    ] {
        let delayed = root.join(format!("{label}-survived"));
        let body = format!(
            "(sleep 2; printf survived > '{}') & printf ready; {}",
            delayed.display(),
            if hang {
                "sleep 9".to_string()
            } else {
                format!("exit {exit}")
            }
        );
        let r = process::capture(
            &root,
            &root,
            label,
            &["/bin/sh".into(), "-c".into(), body],
            1,
        )
        .unwrap();
        assert_eq!(r.timed_out, hang);
        if !hang {
            assert_eq!(r.exit_code, Some(exit));
        }
        assert_eq!(fs::read(r.stdout).unwrap(), b"ready");
    }
    std::thread::sleep(std::time::Duration::from_millis(2200));
    for label in ["zero", "nonzero", "timeout"] {
        assert!(!root.join(format!("{label}-survived")).exists());
    }
}
#[test]
fn inventory_reports_maintained_and_historical_without_execution() {
    let root = dir("inventory");
    fs::create_dir(root.join("artifacts")).unwrap();
    fs::write(root.join("tool.py"), b"raise Exception('must not execute')").unwrap();
    fs::write(root.join("artifacts/past.py"), b"past").unwrap();
    fs::write(root.join("artifacts/cache.pyc"), b"compiled evidence").unwrap();
    let out = root.join("inventory.json");
    inventory::run(&root, &out).unwrap();
    let data: Value = serde_json::from_slice(&fs::read(&out).unwrap()).unwrap();
    assert_eq!(data["total"], 3);
    assert_eq!(
        data["counts"],
        json!({"maintained":1,"historical-or-unexecuted-producer":2})
    );
    assert_eq!(
        data["files"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|f| f["kind"] == "bytecode")
            .count(),
        1
    );
    assert!(inventory::run(&root, &out).is_err());
}
