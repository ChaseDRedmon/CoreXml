use super::*;

#[test]
fn configurations_are_independent_and_strict() {
    for (args, expected) in [
        (vec!["out".into()], ("Release", "Release")),
        (
            vec!["out".into(), "--configuration".into(), "Debug".into()],
            ("Debug", "Release"),
        ),
        (
            vec![
                "out".into(),
                "--consumer-configuration".into(),
                "Debug".into(),
            ],
            ("Release", "Debug"),
        ),
    ] {
        let got = configurations(&args).unwrap();
        assert_eq!((got.0.as_str(), got.1.as_str()), expected);
    }
    for args in [
        vec![],
        vec!["--oops".into()],
        vec!["out".into(), "--configuration".into(), "debug".into()],
        vec!["out".into(), "--configuration".into()],
        vec![
            "out".into(),
            "--configuration".into(),
            "Debug".into(),
            "--configuration".into(),
            "Release".into(),
        ],
    ] {
        assert!(configurations(&args).is_err(), "{args:?}");
    }
}

#[test]
fn nuspec_requires_exact_readme_repository_description_and_no_dependencies() {
    let valid = |extra: &str| {
        format!(
            "<package><metadata><readme>README.md</readme><repository type=\"git\" url=\"https://github.com/ChaseDRedmon/System.Text.Xml\"/><description>XML-first serialization with cached and generated contracts.</description>{extra}</metadata></package>"
        )
    };
    let bytes = valid("");
    assert!(nuspec(bytes.as_bytes(), RUNTIME).is_ok());
    assert!(
        nuspec(
            bytes.trim_end_matches("</metadata></package>").as_bytes(),
            RUNTIME
        )
        .is_err()
    );
    assert!(nuspec(format!("{bytes}{bytes}").as_bytes(), RUNTIME).is_err());
    assert!(nuspec(format!("{bytes}outside").as_bytes(), RUNTIME).is_err());
    for xml in [
        valid("<readme>README.md</readme>"),
        valid("<readme>ABOUT.md</readme>"),
        valid("<repository type=\"hg\" url=\"https://github.com/ChaseDRedmon/System.Text.Xml\"/>"),
        valid("<repository type=\"git\" url=\"https://example.invalid\"/>"),
        valid("<description>Package Description</description>"),
        valid("<dependencies><dependency id=\"x\"/></dependencies>"),
        "<package><metadata>".into(),
        "<!DOCTYPE package><package><metadata/></package>".into(),
    ] {
        assert!(nuspec(xml.as_bytes(), RUNTIME).is_err(), "{xml}");
    }
}

#[test]
fn runtime_policy_rejects_all_original_mismatch_shapes() {
    let canonical = json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Disable"}});
    assert!(runtime_policy(&canonical).is_ok());
    let mut cases = vec![
        json!({"runtimeOptions":{"framework":{"name":"Other.Framework","version":"10.0.8"},"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"},"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"}}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Minor"}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Disable","frameworks":[]}}),
        json!({"runtimeOptions":null}),
        json!(null),
        json!([]),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Disable","frameworks":null}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Disable","frameworks":false}}),
        json!({"runtimeOptions":false}),
        json!({"runtimeOptions":[]}),
        json!({"runtimeOptions":"invalid"}),
        json!({"runtimeOptions":1}),
        json!({"runtimeOptions":{"framework":null,"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":false,"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":[],"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":"invalid","rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":1,"rollForward":"Disable"}}),
    ];
    assert_eq!(cases.len(), 19);
    for config in cases.drain(..) {
        for _configuration in ["Release", "Debug"] {
            assert!(runtime_policy(&config).is_err(), "{config}");
        }
    }
}

#[test]
fn fixture_bytes_are_pinned() {
    assert_eq!(
        sha(CONSUMER.as_bytes()),
        "dd5fae289b57d3d70830df97273a836ba47ce7cefde8cc1d620d1de1e9500a5a"
    );
    assert_eq!(
        sha(INVALID.as_bytes()),
        "6f011842a9a3f729263c0a8ded85e9157e091bdb57fd0f6bf3988dd3bb2577c8"
    );
}

#[test]
fn success_markers_require_exact_tokens_but_preserve_suffixes() {
    let valid = CONSUMER
        .lines()
        .filter_map(|line| line.trim().strip_prefix("Console.WriteLine(\"PACKAGE_"))
        .map(|tail| {
            format!(
                "PACKAGE_{} legitimate-suffix",
                &tail[..tail.find([' ', '"']).unwrap_or(tail.len())]
            )
        })
        .collect::<Vec<_>>()
        .join("\n");
    assert!(success_markers(&valid));
    assert!(!success_markers(&(valid.clone() + "\nPACKAGE_EXTRA")));
    assert!(!success_markers(&(valid.clone() + "\nPACKAGE_CONSUMER_OK")));
    assert!(!success_markers(
        &valid.replace("PACKAGE_", "PACKAGE_PACKAGE_")
    ));
    let mut missing = valid.lines().collect::<Vec<_>>();
    missing.pop();
    assert!(!success_markers(&missing.join("\n")));
}

#[test]
#[cfg(unix)]
fn consumer_temp_directory_cannot_be_inside_repository() {
    assert_eq!(
        unique_work(Path::new("/")).unwrap_err().to_string(),
        "Temporary consumer directory must be outside the repository"
    );
}

#[test]
#[cfg(unix)]
fn package_stage_timeout_retains_partial_bytes_index_and_lossy_log() {
    use std::os::unix::fs::PermissionsExt;
    for name in ["pack-System.Text.Xml", "consumer-build"] {
        let root = crate::tests::dir("package-timeout");
        let fake = root.join("dotnet");
        fs::write(
            &fake,
            "#!/bin/sh\nprintf '\\377\\r\\n'\nprintf '\\376\\n' >&2\n/bin/sleep 9\n",
        )
        .unwrap();
        fs::set_permissions(&fake, fs::Permissions::from_mode(0o755)).unwrap();
        let env = vec![("PATH".into(), root.display().to_string())];
        let mut commands = Vec::new();
        let error = command(
            &root,
            &root,
            &mut commands,
            name,
            vec!["mock".into()],
            None,
            &env,
            1,
        )
        .unwrap_err();
        assert!(error.to_string().contains("timed out"));
        assert_eq!(commands.len(), 1);
        assert_eq!(commands[0]["timed_out"], true);
        assert!(commands[0]["exit_code"].is_null());
        assert_eq!(commands[0]["timeout_seconds"], 1);
        let saved: Value =
            serde_json::from_slice(&fs::read(root.join("commands.json")).unwrap()).unwrap();
        assert_eq!(saved, json!(commands));
        assert_eq!(
            fs::read(root.join(format!("{name}-stdout.bin"))).unwrap(),
            b"\xff\r\n"
        );
        assert_eq!(
            fs::read(root.join(format!("{name}-stderr.bin"))).unwrap(),
            b"\xfe\n"
        );
        assert_eq!(
            fs::read_to_string(root.join(format!("{name}.log"))).unwrap(),
            "\u{fffd}\r\n\u{fffd}\n"
        );
        assert!(!root.join("result.json").exists());
    }
}

#[test]
fn walk_finds_nested_suffix_files() {
    let root = crate::tests::dir("packages-walk");
    fs::create_dir_all(root.join("nested")).unwrap();
    fs::write(root.join("nested/file.XmlSerializer.g.cs"), "x").unwrap();
    fs::write(root.join("other.cs"), "x").unwrap();
    assert_eq!(walk(&root, ".XmlSerializer.g.cs").unwrap().len(), 1);
}
