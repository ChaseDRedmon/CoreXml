#![cfg(unix)]
mod common;
use serde_json::Value;
use std::{fs, os::unix::fs::PermissionsExt, process::Command};

#[test]
fn failed_command_retains_binary_streams_and_blocks_same_label_replay() {
    let root = std::env::temp_dir().join(format!("stx-receipt-integration-{}", std::process::id()));
    fs::create_dir(&root).unwrap();
    let exe = env!("CARGO_BIN_EXE_stx-workflow");
    let args = [
        "capture",
        root.to_str().unwrap(),
        "negative",
        "5",
        "--",
        "/bin/sh",
        "-c",
        "printf 'stdout\r\n'; printf 'stderr\r\n' >&2; exit 17",
    ];
    let result = Command::new(exe).args(args).output().unwrap();
    assert!(!result.status.success());
    assert_eq!(
        fs::read(root.join("negative-stdout.bin")).unwrap(),
        b"stdout\r\n"
    );
    assert_eq!(
        fs::read(root.join("negative-stderr.bin")).unwrap(),
        b"stderr\r\n"
    );
    let exit: Value =
        serde_json::from_slice(&fs::read(root.join("negative-exit.json")).unwrap()).unwrap();
    assert_eq!(exit["exit_code"], 17);
    assert_eq!(exit["streams_complete"], true);
    let old = fs::read(root.join("negative-exit.json")).unwrap();
    assert!(!Command::new(exe).args(args).status().unwrap().success());
    assert_eq!(old, fs::read(root.join("negative-exit.json")).unwrap());
}

#[test]
fn package_launch_failure_retains_none_kinds_without_second_command() {
    let root = std::env::temp_dir().join(format!("stx-launch-integration-{}", std::process::id()));
    fs::create_dir(&root).unwrap();
    common::package_inputs(&root, "Release");
    let output = root.join("result");
    let result = Command::new(env!("CARGO_BIN_EXE_stx-workflow"))
        .args(["--root", root.to_str().unwrap(), "verify-packages", output.to_str().unwrap()])
        .env("PATH", &root)
        .output()
        .unwrap();
    assert!(!result.status.success());
    let exit: Value =
        serde_json::from_slice(&fs::read(output.join("pack-System.Text.Xml-exit.json")).unwrap())
            .unwrap();
    assert!(exit["exit_code"].is_null());
    assert_eq!(exit["stdout_kind"], "NoneType");
    assert_eq!(exit["stderr_kind"], "NoneType");
    let commands: Value =
        serde_json::from_slice(&fs::read(output.join("commands.json")).unwrap()).unwrap();
    assert_eq!(commands.as_array().unwrap().len(), 1);
    assert_eq!(commands[0]["exception"], exit["exception"]);
    assert!(
        !output
            .join("pack-System.Text.Xml.SourceGeneration-attempt.json")
            .exists()
    );
    assert!(!output.join("result.json").exists());
}

#[test]
fn package_derived_log_failure_does_not_destroy_terminal_receipt() {
    let root = std::env::temp_dir().join(format!("stx-log-integration-{}", std::process::id()));
    fs::create_dir(&root).unwrap();
    common::package_inputs(&root, "Release");
    let output = root.join("result");
    fs::write(root.join("dotnet"),"#!/bin/sh\n/bin/mkdir \"$MOCK_OUTPUT/pack-System.Text.Xml.log\"\nprintf 'stdout\\r\\n'\nprintf stderr >&2\n").unwrap();
    fs::set_permissions(root.join("dotnet"), fs::Permissions::from_mode(0o755)).unwrap();
    let result = Command::new(env!("CARGO_BIN_EXE_stx-workflow"))
        .args(["--root", root.to_str().unwrap(), "verify-packages", output.to_str().unwrap()])
        .env("PATH", &root)
        .env("MOCK_OUTPUT", &output)
        .output()
        .unwrap();
    assert!(!result.status.success());
    assert_eq!(
        fs::read(output.join("pack-System.Text.Xml-stdout.bin")).unwrap(),
        b"stdout\r\n"
    );
    assert_eq!(
        fs::read(output.join("pack-System.Text.Xml-stderr.bin")).unwrap(),
        b"stderr"
    );
    let terminal: Value =
        serde_json::from_slice(&fs::read(output.join("pack-System.Text.Xml-exit.json")).unwrap())
            .unwrap();
    let commands: Value =
        serde_json::from_slice(&fs::read(output.join("commands.json")).unwrap()).unwrap();
    assert_eq!(terminal["exit_code"], 0);
    assert_eq!(commands[0]["exit_code"], 0);
    assert!(!output.join("result.json").exists());
}
