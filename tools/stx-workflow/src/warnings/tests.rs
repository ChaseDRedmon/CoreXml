use super::*;
use std::sync::atomic::{AtomicU64, Ordering};

// Retain small private fixtures and receipts; never delete evidence or use real compiler inputs.
fn fixture() -> PathBuf {
    static NEXT: AtomicU64 = AtomicU64::new(0);
    let path = std::env::temp_dir().join(format!(
        "stx-warning-test-{}-{}",
        std::process::id(),
        NEXT.fetch_add(1, Ordering::Relaxed)
    ));
    private_dir(&path).unwrap();
    path.canonicalize().unwrap()
}

fn arguments(root: &Path) -> Vec<String> {
    let inputs = root.join("inputs");
    private_dir(&inputs).unwrap();
    let mut args = vec![root.join("output").display().to_string()];
    for (flag, name) in [
        ("--dotnet-root", "dotnet"),
        ("--illink-analyzer", "ILLink.RoslynAnalyzer.dll"),
        ("--core", "System.Text.Xml.dll"),
        ("--generator", "System.Text.Xml.SourceGeneration.dll"),
        ("--jq", "jq"),
    ] {
        let path = inputs.join(name);
        if flag == "--dotnet-root" {
            private_dir(&path).unwrap();
        } else {
            write_new(&path, b"unit-test input, not a native image").unwrap();
        }
        args.extend([flag.into(), path.display().to_string()]);
    }
    args
}

#[test]
#[cfg(unix)]
fn arguments_require_exact_flags_and_positive_integer_timeout() {
    let root = fixture();
    let args = arguments(&root);
    assert_eq!(Options::parse(&args).unwrap().timeout, 180);
    let mut explicit = args.clone();
    explicit.extend(["--timeout-seconds".into(), "7".into()]);
    assert_eq!(Options::parse(&explicit).unwrap().timeout, 7);
    assert!(Options::parse(&[]).is_err());
    assert!(Options::parse(&["--core".into()]).is_err());
    for index in (1..args.len()).step_by(2) {
        let mut missing = args.clone();
        missing.drain(index..index + 2);
        assert!(Options::parse(&missing).is_err(), "missing {}", args[index]);
        let mut duplicate = args.clone();
        duplicate.extend_from_slice(&args[index..index + 2]);
        assert!(Options::parse(&duplicate).is_err(), "duplicate {}", args[index]);
        let mut no_value = args.clone();
        no_value.remove(index + 1);
        assert!(Options::parse(&no_value).is_err(), "no value {}", args[index]);
        for value in ["relative", "/tmp/injected@response", "/tmp/injected\noption"] {
            let mut unsafe_input = args.clone();
            unsafe_input[index + 1] = value.into();
            assert!(Options::parse(&unsafe_input).is_err(), "{} {value:?}", args[index]);
        }
    }
    for tail in [
        vec!["--unknown", "value"],
        vec!["extra-positional"],
        vec!["--timeout-seconds"],
        vec!["--timeout-seconds", "1", "--timeout-seconds", "2"],
    ] {
        let mut bad = args.clone();
        bad.extend(tail.into_iter().map(str::to_owned));
        assert!(Options::parse(&bad).is_err(), "{bad:?}");
    }
    for value in ["", "0", "-1", "+1", "1.5", "NaN", "inf", "1e2", " 1", "18446744073709551616"] {
        let mut bad = args.clone();
        bad.extend(["--timeout-seconds".into(), value.into()]);
        assert!(Options::parse(&bad).is_err(), "{value:?}");
    }
    assert!(!root.join("output").exists());
}

#[test]
#[cfg(unix)]
fn paths_reject_response_injection_and_uris_have_independent_literal_expectations() {
    for text in [
        "relative/file.cs", "/tmp/a\nb", "/tmp/a\rb", "/tmp/a\tb", "/tmp/a\0b",
        "/tmp/a\"b", "/tmp/a\\b", "/tmp/a@b", "/tmp/a,b", "/tmp/a;b", "/tmp/../b",
    ] {
        assert!(path_text(Path::new(text)).is_err(), "{text:?}");
        assert!(uri(Path::new(text)).is_err(), "{text:?}");
    }
    for (path, expected) in [
        ("/tmp/NegativeConsumer.cs", "file:///tmp/NegativeConsumer.cs"),
        ("/tmp/a b/#?%.cs", "file:///tmp/a%20b/%23%3F%25.cs"),
        ("/tmp/café/雪.cs", "file:///tmp/caf%C3%A9/%E9%9B%AA.cs"),
        ("/tmp/:_-~!$&'()*+=.cs", "file:///tmp/:_-~!$&'()*+=.cs"),
    ] {
        assert_eq!(uri(Path::new(path)).unwrap(), expected);
    }
    use std::os::unix::{ffi::OsStringExt, fs::symlink};
    let invalid = PathBuf::from(std::ffi::OsString::from_vec(b"/tmp/\xff".to_vec()));
    assert!(path_text(&invalid).is_err());
    let root = fixture();
    assert!(input_path(root.join("missing").to_str().unwrap()).is_err());
    let unsafe_target = root.join("unsafe@target");
    write_new(&unsafe_target, b"input").unwrap();
    let alias = root.join("safe-alias");
    symlink(&unsafe_target, &alias).unwrap();
    assert!(input_path(alias.to_str().unwrap()).is_err());
}

#[test]
#[cfg(unix)]
fn output_is_exclusive_and_disjoint_before_any_native_work() {
    use std::os::unix::{fs::symlink, fs::PermissionsExt};
    let root = fixture();
    assert_eq!(fs::metadata(&root).unwrap().permissions().mode() & 0o777, 0o700);
    let mut args = arguments(&root);
    let output = root.join("output");
    assert_eq!(Options::parse(&args).unwrap().output, output);
    assert!(!output.exists());
    private_dir(&output).unwrap();
    assert!(private_dir(&output).is_err());
    assert!(Options::parse(&args).is_err());
    let marker = output.join("keep");
    write_new(&marker, b"original").unwrap();
    assert!(write_new(&marker, b"replacement").is_err());
    assert_eq!(fs::read(&marker).unwrap(), b"original");
    args[0] = marker.display().to_string();
    assert!(Options::parse(&args).is_err());
    args[0] = root.join("missing-parent/output").display().to_string();
    assert!(Options::parse(&args).is_err());
    args[0] = root.join("dangling").display().to_string();
    symlink(root.join("absent"), &args[0]).unwrap();
    assert!(Options::parse(&args).is_err());
    args[0] = root.join("inputs/new-evidence").display().to_string();
    let error = run(&root, &args).unwrap_err().to_string();
    assert!(error.contains("disjoint"), "{error}");
    assert!(!root.join("inputs/new-evidence").exists());
    assert_eq!(fs::read(&marker).unwrap(), b"original");
}

#[test]
#[cfg(unix)]
fn compiler_response_and_environment_keep_the_three_roles_distinct() {
    let root = fixture();
    let args = arguments(&root);
    let o = Options::parse(&args).unwrap();
    private_dir(&o.output).unwrap();
    let gate = Gate { root: &root, options: &o, environment: environment(&o), stages: BTreeMap::new() };
    assert_eq!(gate.compiler(), vec![
        o.dotnet.join("dotnet").display().to_string(), "exec".into(),
        "--fx-version".into(), "10.0.16".into(), "--roll-forward".into(), "Disable".into(),
        o.dotnet.join("sdk/10.0.405/Roslyn/bincore/csc.dll").display().to_string(), "-noconfig".into(),
    ]);
    assert_eq!(gate.environment.len(), 16);
    for (key, value) in [
        ("PATH", "/usr/bin:/bin".to_owned()),
        ("DOTNET_MULTILEVEL_LOOKUP", "0".to_owned()),
        ("HOME", o.output.join("home").display().to_string()),
        ("DOTNET_CLI_HOME", o.output.join("cli-home").display().to_string()),
        ("TMPDIR", o.output.join("tmp").display().to_string()),
        ("DOTNET_ROOT", o.dotnet.display().to_string()),
    ] {
        assert_eq!(gate.environment[key], value);
    }
    assert!(!gate.environment.contains_key("DOTNET_STARTUP_HOOKS"));
    let reference = root.join("ref space.dll");
    let mut roots = Vec::new();
    prepare(&o, &root, &[reference.clone()], &mut roots).unwrap();
    assert_eq!(roots.len(), 6);
    for role in ROLES {
        let dir = o.output.join(role);
        let response = fs::read_to_string(dir.join("compile.rsp")).unwrap();
        let lines = response.lines().collect::<Vec<_>>();
        for required in ["-langversion:14", "-warnaserror", "-nostdlib+", "-debug:portable"] {
            assert!(lines.contains(&required));
        }
        assert!(lines.contains(&format!("-r:\"{}\"", reference.display()).as_str()));
        assert!(lines.contains(&format!("-r:\"{}\"", o.core.display()).as_str()));
        let analyzers = lines.iter().filter(|s| s.starts_with("-analyzer:")).copied().collect::<Vec<_>>();
        let mut expected = Vec::new();
        if role != "analysis-disabled" { expected.push(format!("-analyzer:\"{}\"", o.linker.display())); }
        if role == "positive" { expected.push(format!("-analyzer:\"{}\"", o.generator.display())); }
        assert_eq!(analyzers, expected);
        let source = if role == "positive" { "PositiveConsumer.cs" } else { "NegativeConsumer.cs" };
        let expected_source = format!("\"{}/tests/System.Text.Xml.WarningConsumers/{source}\"", root.display());
        assert_eq!(lines.last().copied(), Some(expected_source.as_str()));
        let expectation: Value = serde_json::from_slice(&fs::read(dir.join("expectation.json")).unwrap()).unwrap();
        assert_eq!(expectation["compiler_exit"], if role == "current" { 1 } else { 0 });
        assert_eq!(expectation["output_DLL"], role != "current");
        assert_eq!(expectation["target_execution"], false);
        assert_eq!(expectation["diagnostic_counts"], json!({
            "IL2026": if role == "current" { 52 } else { 0 },
            "IL3050": if role == "current" { 52 } else { 0 },
        }));
    }
    assert!(prepare(&o, &root, &[reference], &mut roots).is_err());
}

#[test]
#[cfg(unix)]
fn postcheck_pins_detect_bytes_modes_membership_and_symlinks() {
    use std::os::unix::{fs::PermissionsExt, fs::symlink};
    let root = fixture();
    let input = root.join("input");
    private_dir(&input).unwrap();
    let file = input.join("a");
    write_new(&file, b"abc").unwrap();
    fs::set_permissions(&file, fs::Permissions::from_mode(0o600)).unwrap();
    let roots = vec![input.clone()];
    let before = snapshot(&roots).unwrap();
    assert_eq!(before, snapshot(&roots).unwrap());
    let p = &before[file.to_str().unwrap()];
    assert_eq!(p["bytes"], 3);
    assert_eq!(p["mode"], 0o600);
    assert_eq!(p["sha256"], "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    fs::write(&file, b"abd").unwrap();
    assert_ne!(before, snapshot(&roots).unwrap());
    fs::write(&file, b"abc").unwrap();
    assert_eq!(before, snapshot(&roots).unwrap());
    fs::set_permissions(&file, fs::Permissions::from_mode(0o400)).unwrap();
    assert_ne!(before, snapshot(&roots).unwrap());
    fs::set_permissions(&file, fs::Permissions::from_mode(0o600)).unwrap();
    assert_eq!(before, snapshot(&roots).unwrap());
    // Rename preserves file bytes/modes and directory mode, but changes tree membership.
    let renamed = input.join("b");
    fs::rename(&file, &renamed).unwrap();
    assert_ne!(before, snapshot(&roots).unwrap());
    fs::rename(&renamed, &file).unwrap();
    assert_eq!(before, snapshot(&roots).unwrap());
    write_new(&input.join("extra"), b"new member").unwrap();
    assert_ne!(before, snapshot(&roots).unwrap());
    symlink(&file, input.join("link")).unwrap();
    assert!(snapshot(&roots).is_err());
}

#[test]
#[cfg(unix)]
fn checker_exit_policy_is_not_compiler_or_diagnostic_acceptance() {
    use std::os::unix::fs::PermissionsExt;
    let root = fixture();
    let args = arguments(&root);
    let o = Options::parse(&args).unwrap();
    private_dir(&o.output).unwrap();
    private_dir(&o.output.join("captures")).unwrap();
    let mut gate = Gate { root: &root, options: &o, environment: environment(&o), stages: BTreeMap::new() };
    let source = root.join("source space#雪.cs");
    let sarif = root.join("unparsed-unit-test.sarif");
    // This stub tests checker argv/exit plumbing only. No compiler is substituted or invoked.
    for (label, exit, reject, accepted) in [
        ("zero-accept", 0, false, true),
        ("nonzero-reject", 5, true, true),
        ("nonzero-not-accept", 5, false, false),
        ("zero-not-reject", 0, true, false),
    ] {
        fs::write(&o.jq, format!("#!/bin/sh\nprintf checker-stdout\nprintf checker-stderr >&2\nexit {exit}\n")).unwrap();
        fs::set_permissions(&o.jq, fs::Permissions::from_mode(0o700)).unwrap();
        assert_eq!(gate.checker(label, "current", &source, &sarif, reject).is_ok(), accepted);
        let stage = &gate.stages[label];
        assert_eq!(stage["terminal"]["exit_code"], exit);
        assert_eq!(stage["status"], if !accepted { "FAILED" } else if reject { "EXPECTED_REJECTION_PASS" } else { "EXACT_DIAGNOSTICS_PASS" });
        assert_eq!(fs::read(o.output.join(format!("captures/{label}-stdout.bin"))).unwrap(), b"checker-stdout");
        let attempt: Value = serde_json::from_slice(&fs::read(o.output.join(format!("captures/{label}-attempt.json"))).unwrap()).unwrap();
        let command = attempt["command"].as_array().unwrap();
        assert_eq!(&command[..2], &[json!("/usr/bin/env"), json!("-i")]);
        let checker = command.iter().position(|a| a == &json!(o.jq)).unwrap();
        let allowlist = gate.environment.iter().map(|(k, v)| json!(format!("{k}={v}"))).collect::<Vec<_>>();
        assert_eq!(&command[2..checker], allowlist.as_slice());
        assert_eq!(&command[checker + 1..], &[
            json!("-e"), json!("--slurpfile"), json!("expected"),
            json!(root.join("tests/System.Text.Xml.WarningConsumers/expected.json")),
            json!("--arg"), json!("role"), json!("current"), json!("--arg"), json!("uri"),
            json!(format!("file://{}/source%20space%23%E9%9B%AA.cs", root.display())),
            json!("-f"), json!(root.join("tests/System.Text.Xml.WarningConsumers/check-consumer.jq")), json!(sarif),
        ]);
        assert_eq!(attempt["automatic_retry"], false);
    }
    assert!(!o.output.join("summary.json").exists());
    assert!(!o.output.join("current/Consumer.dll").exists());
}
