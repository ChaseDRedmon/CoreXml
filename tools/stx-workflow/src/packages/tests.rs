use super::*;

#[test]
fn preview_versions_are_lexical_and_options_are_strict() {
    for version in ["0.1.0-preview.1", "999999999999999999999999.2.3-preview.999999999999999999999"] {
        assert!(preview_version(version));
        assert!(configurations(&["out".into(), "--package-version".into(), version.into()]).is_ok());
    }
    for version in ["", "0.0.0-local", "01.2.3-preview.1", "1.02.3-preview.1",
        "1.2.03-preview.1", "1.2.3-preview.0", "1.2.3-preview.01", "1.2.3-preview.+1",
        "1.2.3-preview.１", "1.2.3-preview.1+meta", "1.2.3-preview.1 ",
        " 1.2.3-preview.1", "../1.2.3-preview.1", "[1.2.3-preview.1]",
        "1.2.3-preview.1;X=Y", "1.2.3-preview.<1>", "1.2-preview.1",
        "1.2.3.4-preview.1", "-1.2.3-preview.1", "1.2.3-rc.1"] {
        assert!(!preview_version(version), "{version}");
        assert!(configurations(&["out".into(), "--package-version".into(), version.into()]).is_err());
    }
    assert!(configurations(&["out".into(), "--package-version".into()]).is_err());
    assert!(configurations(&["out".into(), "--package-version".into(), "0.1.0-preview.1".into(),
        "--package-version".into(), "0.1.0-preview.1".into()]).is_err());
}

#[test]
fn nuspec_identity_is_required_once_for_both_packages() {
    for name in [RUNTIME, GENERATOR] {
        let description = if name == GENERATOR {
            "[Core Tier] Source generator for CoreXml contracts."
        } else {
            "[Core Tier] XML-first serialization with cached and generated contracts."
        };
        for version in [VERSION, "0.1.0-preview.1"] {
            let identity = format!("<id>{name}</id><version>{version}</version>");
            let document = format!("<package><metadata>{identity}<readme>README.md</readme><repository type=\"git\" url=\"https://github.com/ChaseDRedmon/CoreXml\"/><description>{description}</description></metadata></package>");
            assert!(nuspec(document.as_bytes(), name, version, description).is_ok());
            for bad in [format!("<version>{version}</version>"), format!("<id>{name}</id>"),
                format!("<id>Wrong</id><version>{version}</version>"),
                format!("<id>{name}</id><version>9.9.9-preview.9</version>"),
                format!("{identity}<id>{name}</id>"), format!("{identity}<version>{version}</version>")] {
                assert!(nuspec(document.replace(&identity, &bad).as_bytes(), name, version, description).is_err(), "{bad}");
            }
        }
    }
}

#[test]
fn project_description_reads_core_tier_csproj_and_rejects_invalid() {
    let root = crate::tests::dir("project-description");
    let good_dir = root.join("src/CoreXml");
    fs::create_dir_all(&good_dir).unwrap();
    fs::write(
        good_dir.join("CoreXml.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>[Core Tier] XML-first serialization.</Description></PropertyGroup></Project>",
    )
    .unwrap();
    assert_eq!(
        project_description(&root, "CoreXml").unwrap(),
        "[Core Tier] XML-first serialization."
    );

    let cdata_dir = root.join("src/CDataDesc");
    fs::create_dir_all(&cdata_dir).unwrap();
    fs::write(
        cdata_dir.join("CDataDesc.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description><![CDATA[[Core Tier] XML & fast.]]></Description></PropertyGroup></Project>",
    )
    .unwrap();
    assert_eq!(
        project_description(&root, "CDataDesc").unwrap(),
        "[Core Tier] XML & fast."
    );

    let entity_dir = root.join("src/EntityDesc");
    fs::create_dir_all(&entity_dir).unwrap();
    fs::write(
        entity_dir.join("EntityDesc.csproj"),
        "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>[Core Tier] XML &amp; &#65;.</Description></PropertyGroup></Project>",
    )
    .unwrap();
    assert_eq!(
        project_description(&root, "EntityDesc").unwrap(),
        "[Core Tier] XML & A."
    );

    for (name, xml) in [
        ("Missing", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup></PropertyGroup></Project>"),
        ("Empty", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>   </Description></PropertyGroup></Project>"),
        ("Unprefixed", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>XML-first serialization.</Description></PropertyGroup></Project>"),
        ("PrefixOnly", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>[Core Tier] </Description></PropertyGroup></Project>"),
        ("Duplicate", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>[Core Tier] A</Description><Description>[Core Tier] B</Description></PropertyGroup></Project>"),
        ("Truncated", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>[Core Tier] Truncated</Description>"),
        ("Dtd", "<!DOCTYPE Project><Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Description>[Core Tier] Bad</Description></PropertyGroup></Project>"),
        ("MultiRoot", "<Project><PropertyGroup><Description>[Core Tier] One</Description></PropertyGroup></Project><Project/>"),
        ("TrailingText", "<Project><PropertyGroup><Description>[Core Tier] One</Description></PropertyGroup></Project>junk"),
        ("UnknownEntity", "<Project><PropertyGroup><Description>[Core Tier] &unknown;</Description></PropertyGroup></Project>"),
        ("NulCharRef", "<Project><PropertyGroup><Description>[Core Tier] &#0;</Description></PropertyGroup></Project>"),
        ("C0DecCharRef", "<Project><PropertyGroup><Description>[Core Tier] &#1;</Description></PropertyGroup></Project>"),
        ("C0HexCharRef", "<Project><PropertyGroup><Description>[Core Tier] &#x1B;</Description></PropertyGroup></Project>"),
        ("RefOutsideRoot", "<Project><PropertyGroup><Description>[Core Tier] Ok</Description></PropertyGroup></Project>&amp;"),
    ] {
        let dir = root.join("src").join(name);
        fs::create_dir_all(&dir).unwrap();
        fs::write(dir.join(format!("{name}.csproj")), xml).unwrap();
        assert!(project_description(&root, name).is_err(), "{name}");
    }
}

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
    let expected = "[Core Tier] XML-first serialization with cached and generated contracts.";
    let valid = |extra: &str| {
        format!(
            "<package><metadata><id>CoreXml</id><version>0.0.0-local</version><readme>README.md</readme><repository type=\"git\" url=\"https://github.com/ChaseDRedmon/CoreXml\"/><description>{expected}</description>{extra}</metadata></package>"
        )
    };
    let bytes = valid("");
    let old_complete = bytes.replace("<id>CoreXml</id><version>0.0.0-local</version>", "");
    assert!(nuspec(old_complete.as_bytes(), RUNTIME, VERSION, expected).is_err());
    assert!(nuspec(bytes.as_bytes(), RUNTIME, VERSION, expected).is_ok());
    assert!(nuspec(bytes.as_bytes(), RUNTIME, VERSION, "").is_err());
    assert!(
        nuspec(
            bytes.trim_end_matches("</metadata></package>").as_bytes(),
            RUNTIME, VERSION, expected
        )
        .is_err()
    );
    assert!(nuspec(format!("{bytes}{bytes}").as_bytes(), RUNTIME, VERSION, expected).is_err());
    assert!(nuspec(format!("{bytes}outside").as_bytes(), RUNTIME, VERSION, expected).is_err());
    let entity_desc = "<package><metadata><id>CoreXml</id><version>0.0.0-local</version><readme>README.md</readme><repository type=\"git\" url=\"https://github.com/ChaseDRedmon/CoreXml\"/><description>[Core Tier] XML &amp; &#65;.</description></metadata></package>";
    assert!(nuspec(entity_desc.as_bytes(), RUNTIME, VERSION, "[Core Tier] XML & A.").is_ok());
    for xml in [
        valid("<readme>README.md</readme>"),
        valid("<readme>ABOUT.md</readme>"),
        valid("<repository type=\"hg\" url=\"https://github.com/ChaseDRedmon/CoreXml\"/>"),
        valid("<repository type=\"git\" url=\"https://example.invalid\"/>"),
        valid("<description>Package Description</description>"),
        valid("<dependencies><dependency id=\"x\"/></dependencies>"),
        valid("<title>&unknown;</title>"),
        valid("<title>&#0;</title>"),
        valid("<title>&#1;</title>"),
        valid("<title>&#x1B;</title>"),
        format!("{bytes}&amp;"),
        "<package><metadata>".into(),
        "<!DOCTYPE package><package><metadata/></package>".into(),
    ] {
        assert!(nuspec(xml.as_bytes(), RUNTIME, VERSION, expected).is_err(), "{xml}");
    }
}

#[test]
fn runtime_policy_rejects_all_original_mismatch_shapes() {
    let canonical = json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Disable"}});
    assert!(runtime_policy(&canonical).is_ok());
    let mut cases = vec![
        json!({"runtimeOptions":{"framework":{"name":"Other.Framework","version":"10.0.16"},"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"},"rollForward":"Disable"}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"}}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Minor"}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Disable","frameworks":[]}}),
        json!({"runtimeOptions":null}),
        json!(null),
        json!([]),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Disable","frameworks":null}}),
        json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Disable","frameworks":false}}),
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
        "426d49a05e9e374e9abdfd89d91a81e4304aa4a2daa506c3713346b370543aba"
    );
    assert_eq!(
        sha(INVALID.as_bytes()),
        "852a25c21cb3d787aa0b912499479f9217cd4c75ac299d6060f26ccc2881b961"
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
    for name in ["pack-CoreXml", "consumer-build"] {
        let root = crate::tests::dir("package-timeout");
        let executable_root = crate::tests::dir("package-timeout-executable");
        let fake = executable_root.join("dotnet");
        fs::write(
            &fake,
            "#!/bin/sh\nprintf '\\377\\r\\n'\nprintf '\\376\\n' >&2\n/bin/sleep 9\n",
        )
        .unwrap();
        fs::set_permissions(&fake, fs::Permissions::from_mode(0o755)).unwrap();
        let env = vec![("PATH".into(), executable_root.display().to_string())];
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

// Independent literal oracle: never derive expected diagnostics from negative_causes/output.
fn literal_causes(name: &str) -> Vec<Value> {
    match name {
        "missing-analyzer-build" => vec![
            json!({"id":"CS0534","line":631,"column":22,"message":"'PackageContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
            json!({"id":"CS0534","line":641,"column":22,"message":"'PackageNamedDefaultContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
            json!({"id":"CS0534","line":644,"column":22,"message":"'PackageNamedMetadataContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
            json!({"id":"CS0534","line":662,"column":22,"message":"'PackageLayoutDefaultContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
            json!({"id":"CS0534","line":665,"column":22,"message":"'PackageLayoutMetadataContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
            json!({"id":"CS0534","line":669,"column":22,"message":"'PackageFormatDefaultContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
            json!({"id":"CS0534","line":672,"column":22,"message":"'PackageFormatMetadataContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
        ],
        "invalid-setting-build" => vec![
            json!({"id":"CXMLG005","line":5,"column":29,"message":"'MaxDepth' must be an integer constant from 1 through 1024."}),
            json!({"id":"CS0534","line":7,"column":22,"message":"'BadContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'"}),
        ],
        _ => panic!("unknown test case"),
    }
}

fn literal_records(name: &str, source: &str, project: &str) -> Vec<String> {
    literal_causes(name).iter().map(|cause| format!(
        "{source}({},{}): error {}: {} [{project}]\n",
        cause["line"], cause["column"], cause["id"].as_str().unwrap(),
        cause["message"].as_str().unwrap(),
    )).collect()
}

fn owner_files(root: &Path) -> PathBuf {
    let case = root.join("case space Ω");
    fs::create_dir(&case).unwrap();
    fs::write(case.join("Program.cs"), CONSUMER).unwrap();
    fs::write(case.join("Consumer.csproj"), b"<Project />").unwrap();
    case.join("Consumer.csproj")
}

fn read_json(path: &Path) -> Value {
    serde_json::from_slice(&fs::read(path).unwrap()).unwrap()
}

#[test]
fn independent_negative_causes_match_fixture_declarations() {
    for (name, fixture, count) in [
        ("missing-analyzer-build", CONSUMER, 7),
        ("invalid-setting-build", INVALID, 2),
    ] {
        let expected = literal_causes(name);
        assert_eq!(expected.len(), count);
        assert_eq!(negative_causes(name).unwrap(), expected);
        let mut unique = std::collections::BTreeSet::new();
        for cause in &expected {
            assert!(unique.insert(cause.to_string()));
            let row = cause["line"].as_u64().unwrap() as usize;
            let column = cause["column"].as_u64().unwrap() as usize;
            let line = fixture.lines().nth(row - 1).unwrap();
            let identifier = cause["message"].as_str().unwrap().split('\'').nth(1).unwrap();
            assert_eq!(line.find(identifier).unwrap() + 1, column);
            assert!(line[column - 1..].starts_with(identifier));
            assert_eq!(fixture.lines().filter(|line| line.contains(&format!("class {identifier} :"))).count(),
                if identifier == "MaxDepth" { 0 } else { 1 });
        }
    }
    assert!(negative_causes("unknown-build").is_err());
}

#[test]
fn negative_records_are_cause_exclusive_and_summary_bounded() {
    for name in ["missing-analyzer-build", "invalid-setting-build"] {
        let root = crate::tests::dir("negative-records");
        let project = owner_files(&root);
        let source = project.parent().unwrap().join("Program.cs");
        let expected = literal_causes(name);
        let lines = literal_records(name, source.to_str().unwrap(), project.to_str().unwrap());
        let full = lines.concat();
        let parse = |out: &str, err: &str| negative_records(out, err, &root, &project, &expected);
        let accepted = parse(&full, "").unwrap();
        assert_eq!(accepted["originals"], expected.len());
        assert_eq!(accepted["summary_copies"], 0);
        assert!(accepted["records"].as_array().unwrap().iter().all(|r| r["disposition"] == "original"));
        assert!(parse(&lines.iter().rev().cloned().collect::<String>(), "").is_ok());
        assert!(parse(&lines[..1].concat(), &lines[1..].concat()).is_ok());
        let summary = format!("{full}Build FAILED.\n{full}    {} Error(s)\n", expected.len());
        let copied = parse(&summary, "").unwrap();
        assert_eq!(copied["summary_copies"], expected.len());
        assert_eq!(copied["records"].as_array().unwrap().iter().filter(|r| r["disposition"] == "summary-copy").count(), expected.len());
        let footer = format!("    {} Error(s)\n", expected.len());
        assert!(parse(&format!("{full}{footer}"), "").is_ok());
        assert!(parse(&format!("{full}\t{} Error(s)\t\n", expected.len()), "").is_ok());
        assert!(parse(&lines[..1].concat(), &format!("{}{footer}", lines[1..].concat())).is_ok());
        let relative = literal_records(name,
            source.strip_prefix(&root).unwrap().to_str().unwrap(),
            project.strip_prefix(&root).unwrap().to_str().unwrap()).concat();
        assert!(parse(&relative, "").is_ok());
        let reject = |bad: String, err: &str| {
            assert_ne!((&bad, err), (&full, ""));
            assert!(parse(&bad, err).is_err(), "accepted {name}: {bad:?} stderr={err:?}");
        };
        for malformed in [
            format!("{full}Build FAILED.\n"),
            format!("{full}Build FAILED.\n{footer}"),
            format!("{full}Build FAILED.\n{}", lines[..1].concat()),
            format!("{full}Build FAILED.\n{}{footer}", lines[..1].concat()),
            format!("{full}Build FAILED.\n{full}"),
            format!("{full}Build FAILED.\n{full}    0 Error(s)\n"),
            format!("{full}Build FAILED.\n{full}    999 Error(s)\n"),
            format!("{full}Build FAILED.\n{full}    {}0 Error(s)\n", usize::MAX),
            format!("{summary}{footer}"),
            format!("{full}{footer}{footer}"),
            format!("{full}{footer}Build FAILED.\n{full}{footer}"),
        ] { reject(malformed, ""); }
        reject(format!("{full}Build FAILED.\n{full}"), &footer);
        reject(format!("{full}{footer}"), &footer);
        for (i, line) in lines.iter().enumerate() {
            let mut missing = lines.clone();
            missing.remove(i);
            reject(missing.concat(), "");
            let cause = &expected[i];
            let id = cause["id"].as_str().unwrap();
            let message = cause["message"].as_str().unwrap();
            let identity = message.split('\'').nth(1).unwrap();
            let mut changes = vec![
                line.replace(id, "CS9999"),
                line.replace(identity, "UnrelatedContext"),
                line.replace(message, "a different full error message"),
                line.replace("Program.cs", "Other.cs"),
                line.replace("Consumer.csproj", "Other.csproj"),
                line.replace(&format!("({},", cause["line"]), "(999,"),
                line.replace(&format!(",{}):", cause["column"]), ",1):"),
                line.replace(&format!(",{}):", cause["column"]), ",0):"),
                line.replace(": error ", ": Error "),
                line.replace(": error ", ": ERROR "),
                line.replace(&format!("error {id}:"), "error :"),
                line.replace("): error", "):error"),
                line[..line.find(" [").unwrap()].to_string() + "\n",
            ];
            // A member mutation applies to CS0534; a distinct setting mutation applies to CXMLG005.
            if id == "CXMLG005" {
                changes.push(line.replace("MaxDepth", "IndentSize"));
            } else {
                changes.push(line.replace("GetTypeInfo(Type)", "GetTypeInfo(OtherType)"));
            }
            for changed in changes {
                assert_ne!(&changed, line);
                let mut bad = lines.clone();
                bad[i] = changed;
                reject(bad.concat(), "");
            }
            reject(format!("{full}{line}"), "");
            reject(format!("{summary}{line}"), "");
            let mut changed_summary = lines.clone();
            changed_summary[i] = line.replace(source.to_str().unwrap(), source.strip_prefix(&root).unwrap().to_str().unwrap());
            reject(format!("{full}Build FAILED.\n{}", changed_summary.concat()), "");
            changed_summary[i] = line.replace(id, "MSB9999");
            reject(format!("{full}Build FAILED.\n{}", changed_summary.concat()), "");
            reject(format!("{}Build FAILED.\n{line}", missing.concat()), "");
            reject(format!("{}ordinary {id} token\n", missing.concat()), "");
            let split = line.find(": error ").unwrap() + 5;
            reject(format!("{}{}\n", missing.concat(), &line[..split]), &line[split..]);
        }
        for extra in [
            "error CS9999: unknown\n", "error MSB9999: infrastructure\n", "error : codeless\n",
            "ordinary error-bearing text CS0534\n", "ERROR CS0534\n", "1 Error(s)\n",
        ] { reject(format!("{full}{extra}"), ""); }
        reject("CS0534 CXMLG005\n".into(), "");
        reject(full.trim_end_matches('\n').to_string(), "");
        reject(full.replace('\n', "\r\n"), "");
        reject(full.replace("error ", "error \u{1b}"), "");
        reject(format!("{summary}Build FAILED.\n"), "");
        reject(format!("Build FAILED.\n{full}"), "");
    }
}

#[test]
#[cfg(unix)]
fn negative_diagnostic_owners_require_real_unaliased_paths() {
    use std::os::unix::fs::symlink;
    let root = crate::tests::dir("diagnostic-owner");
    let project = owner_files(&root);
    let case = project.parent().unwrap();
    let source = case.join("Program.cs");
    let other = root.join("other");
    fs::create_dir(&other).unwrap();
    for file in ["Program.cs", "Consumer.csproj"] { fs::write(other.join(file), b"other").unwrap(); }
    symlink(case, root.join("alias")).unwrap();
    symlink(&source, root.join("source-alias.cs")).unwrap();
    symlink(&project, root.join("project-alias.csproj")).unwrap();
    let causes = literal_causes("invalid-setting-build");
    for (owner, alias) in [(&source, "source-alias.cs"), (&project, "project-alias.csproj")] {
        let relative = owner.strip_prefix(&root).unwrap().to_str().unwrap();
        assert_eq!(diagnostic_path(&root, owner.to_str().unwrap()).unwrap(), *owner);
        assert_eq!(diagnostic_path(&root, relative).unwrap(), *owner);
        let filename = owner.file_name().unwrap().to_str().unwrap();
        let candidates = [
            root.join("missing").join(filename).display().to_string(),
            other.join(filename).display().to_string(),
            root.join(alias).display().to_string(),
            format!("{}/alias/{filename}", root.display()),
            format!("{}/./{filename}", case.display()),
            format!("{}/other/../case space Ω/{filename}", root.display()),
            format!("{}/alias/../case space Ω/{filename}", root.display()),
            format!("{}//{filename}", case.display()),
            format!("{}\\{filename}", case.display()),
            format!("{}/\t{filename}", case.display()),
            format!("{}/", owner.display()),
        ];
        for printed in candidates {
            assert_ne!(printed, owner.to_str().unwrap());
            let (s, p) = if owner == &source {
                (printed.as_str(), project.to_str().unwrap())
            } else { (source.to_str().unwrap(), printed.as_str()) };
            let raw = literal_records("invalid-setting-build", s, p).concat();
            assert!(negative_records(&raw, "", &root, &project, &causes).is_err(), "{printed}");
        }
        assert!(diagnostic_path(Path::new("relative-cwd"), relative).is_err());
    }
    for (s, p) in [
        (source.to_str().unwrap(), project.to_str().unwrap()),
        (source.strip_prefix(&root).unwrap().to_str().unwrap(), project.strip_prefix(&root).unwrap().to_str().unwrap()),
    ] {
        assert!(negative_records(&literal_records("invalid-setting-build", s, p).concat(), "", &root, &project, &causes).is_ok());
    }
}

// Used only by the two owned-command groups. Shell output is plumbing, not compiler proof.
#[cfg(unix)]
struct NegativeCommand {
    root: PathBuf,
    out: PathBuf,
    executable: PathBuf,
    project: PathBuf,
    transcript: String,
    env: Vec<(String, String)>,
    evidence: PackageEvidence,
    commands: Vec<Value>,
}
#[cfg(unix)]
impl NegativeCommand {
    fn new(name: &str) -> Self {
        let root = crate::tests::dir("negative-command-cwd");
        let project = owner_files(&root);
        fs::write(project.parent().unwrap().join("Program.cs"),
            if name == "missing-analyzer-build" { CONSUMER } else { INVALID }).unwrap();
        let transcript = literal_records(name,
            project.parent().unwrap().join("Program.cs").to_str().unwrap(),
            project.to_str().unwrap()).concat();
        fs::write(root.join("transcript"), &transcript).unwrap();
        let executable = crate::tests::dir("negative-command-executable");
        let out = crate::tests::dir("negative-command-evidence");
        let evidence = PackageEvidence::new(&out).unwrap();
        let env = vec![
            ("PATH".into(), executable.display().to_string()),
            ("INPUT".into(), root.join("transcript").display().to_string()),
            ("OUTPUT".into(), out.display().to_string()),
            ("CASE".into(), project.parent().unwrap().display().to_string()),
        ];
        Self { root, out, executable, project, transcript, env, evidence, commands: Vec::new() }
    }
    fn script(&self, body: &str) {
        use std::os::unix::fs::PermissionsExt;
        let path = self.executable.join("dotnet");
        fs::write(&path, format!("#!/bin/sh\nset -eu\n{body}\n")).unwrap();
        fs::set_permissions(path, fs::Permissions::from_mode(0o755)).unwrap();
    }
    fn run(&mut self, name: &str, negative: bool, timeout: u64) -> Result<String, Box<dyn Error>> {
        command_with_evidence(&self.root, &self.out, &mut self.evidence, &mut self.commands,
            name, vec!["build".into(), self.project.display().to_string(), "--no-restore".into()],
            if negative { Some("owned literal diagnostic") } else { None }, &self.env, timeout, None)
    }
}

#[test]
#[cfg(unix)]
fn negative_command_requires_exact_exit_and_complete_raw_utf8() {
    for name in ["missing-analyzer-build", "invalid-setting-build"] {
        for stream in ["stdout", "stderr"] {
            let mut f = NegativeCommand::new(name);
            f.script(if stream == "stdout" { "/bin/cat \"$INPUT\"; exit 1" } else { "/bin/cat \"$INPUT\" >&2; exit 1" });
            assert_eq!(f.run(name, true, 5).unwrap(), f.transcript);
            let accepted = read_json(&f.out.join(format!("{name}-negative-accepted.json")));
            assert_eq!(accepted["accepted"]["originals"], literal_causes(name).len());
            assert_eq!(accepted["accepted"]["summary_copies"], 0);
            for record in accepted["accepted"]["records"].as_array().unwrap() {
                assert_eq!(record["stream"], stream);
                assert_eq!(record["disposition"], "original");
                assert_eq!(record["source"], json!(f.project.parent().unwrap().join("Program.cs")));
                assert_eq!(record["project"], json!(f.project));
            }
            for raw_stream in ["stdout", "stderr"] {
                assert_eq!(fs::read(f.out.join(format!("{name}-{raw_stream}.bin"))).unwrap(),
                    if stream == raw_stream { f.transcript.as_bytes() } else { b"" });
            }
            let attempt = read_json(&f.out.join(format!("{name}-attempt.json")));
            assert_eq!(attempt["cwd"], json!(f.root));
            assert_eq!(attempt["command"], json!(["dotnet", "build", f.project.to_str().unwrap(), "--no-restore"]));
            let terminal = read_json(&f.out.join(format!("{name}-exit.json")));
            assert_eq!(terminal["exit_code"], 1);
            assert_eq!(terminal["streams_complete"], true);
            assert_eq!(terminal["timed_out"], false);
            assert!(terminal["signal"].is_null());
            assert_eq!(read_json(&f.out.join("commands.json")), json!(f.commands));
            assert_eq!(f.commands.len(), 1);
            assert_eq!(f.commands[0]["exit_code"], 1);
            assert!(f.commands[0]["retained_evidence"].as_object().unwrap().contains_key(&format!("{name}-negative-accepted.json")));
            f.evidence.check().unwrap();
            assert!(!f.out.join("result.json").exists());
        }
        for failure in ["exit0", "exit2", "exit17", "signal", "timeout", "utf8-out", "utf8-err"] {
            let mut f = NegativeCommand::new(name);
            let end = match failure {
                "exit0" => "exit 0", "exit2" => "exit 2", "exit17" => "exit 17",
                "signal" => "kill -TERM $$", "timeout" => "/bin/sleep 9",
                "utf8-out" => "printf '\\377'; exit 1", "utf8-err" => "printf '\\376' >&2; exit 1",
                _ => unreachable!(),
            };
            f.script(&format!("/bin/cat \"$INPUT\"\n{end}"));
            assert!(f.run(name, true, if failure == "timeout" { 1 } else { 5 }).is_err(), "{failure}");
            let mut expected_out = f.transcript.as_bytes().to_vec();
            if failure == "utf8-out" { expected_out.push(255); }
            assert_eq!(fs::read(f.out.join(format!("{name}-stdout.bin"))).unwrap(), expected_out);
            assert_eq!(fs::read(f.out.join(format!("{name}-stderr.bin"))).unwrap(),
                if failure == "utf8-err" { vec![254] } else { vec![] });
            let terminal = read_json(&f.out.join(format!("{name}-exit.json")));
            assert_eq!(terminal["streams_complete"], true);
            assert_eq!(terminal["timed_out"], failure == "timeout");
            match failure {
                "exit0" => assert_eq!(terminal["exit_code"], 0),
                "exit2" => assert_eq!(terminal["exit_code"], 2),
                "exit17" => assert_eq!(terminal["exit_code"], 17),
                "signal" => { assert_eq!(terminal["signal"], libc::SIGTERM); assert!(terminal["exit_code"].is_null()); }
                "timeout" => { assert!(terminal["exit_code"].is_null()); assert_eq!(terminal["signal"], libc::SIGKILL); }
                _ => assert_eq!(terminal["exit_code"], 1),
            }
            assert_eq!(f.commands.len(), 1);
            assert_eq!(f.commands[0]["exit_code"], terminal["exit_code"]);
            assert_eq!(read_json(&f.out.join("commands.json")), json!(f.commands));
            assert!(!f.out.join(format!("{name}-negative-accepted.json")).exists());
            assert!(f.commands[0].get("retained_evidence").is_none());
            assert!(!f.out.join("result.json").exists());
        }
    }
}

#[test]
#[cfg(unix)]
fn selected_negative_dll_and_case_membership_stay_fenced() {
    use std::os::unix::fs::{PermissionsExt, symlink};
    for name in ["missing-analyzer", "invalid-setting"] {
        for cc in ["Release", "Debug"] {
            let other = if cc == "Release" { "Debug" } else { "Release" };
            for relative in ["bin/{cc}/net10.0/Consumer.dll", "obj/{cc}/net10.0/Consumer.dll",
                "obj/{cc}/net10.0/ref/Consumer.dll", "obj/{cc}/net10.0/refint/Consumer.dll",
                "obj/{cc}/intermediate/deep/Consumer.dll"] {
                let root = crate::tests::dir("negative-dll");
                assert!(negative_dll_absent(&root, cc, name).is_ok());
                let opposite = root.join(relative.replace("{cc}", other));
                fs::create_dir_all(opposite.parent().unwrap()).unwrap();
                fs::write(&opposite, b"opposite allowed").unwrap();
                assert!(negative_dll_absent(&root, cc, name).is_ok());
                let output = crate::tests::dir("negative-dll-evidence");
                let mut evidence = PackageEvidence::new(&output).unwrap();
                let mut pins = Vec::new();
                pin_package_path(&root, false, &mut evidence, "case", &mut pins).unwrap();
                check_package_pins(&pins).unwrap();
                let selected = root.join(relative.replace("{cc}", cc));
                fs::create_dir_all(selected.parent().unwrap()).unwrap();
                fs::write(&selected, b"selected rejected").unwrap();
                assert!(negative_dll_absent(&root, cc, name).is_err());
                assert!(check_package_pins(&pins).is_err());
            }
            for relative in ["Program.cs", "Consumer.csproj", "obj/generated/Context.g.cs", "bin/{cc}/net10.0/Consumer.pdb"] {
                for mutation in ["add", "drop", "rename", "bytes", "mode", "symlink", "special"] {
                    let root = crate::tests::dir("case-pins");
                    let path = root.join(relative.replace("{cc}", cc));
                    fs::create_dir_all(path.parent().unwrap()).unwrap();
                    fs::write(&path, b"pinned").unwrap();
                    fs::set_permissions(&path, fs::Permissions::from_mode(0o644)).unwrap();
                    let output = crate::tests::dir("case-pin-evidence");
                    let mut evidence = PackageEvidence::new(&output).unwrap();
                    let mut pins = Vec::new();
                    pin_package_path(&root, false, &mut evidence, "case", &mut pins).unwrap();
                    let before = pins.clone();
                    match mutation {
                        "add" => fs::write(root.join("late-member"), b"late").unwrap(),
                        "drop" => fs::remove_file(&path).unwrap(),
                        "rename" => fs::rename(&path, path.with_extension("renamed")).unwrap(),
                        "bytes" => fs::write(&path, b"changed").unwrap(),
                        "mode" => fs::set_permissions(&path, fs::Permissions::from_mode(0o600)).unwrap(),
                        "symlink" => symlink(&path, root.join("late-alias")).unwrap(),
                        "special" => {
                            let fifo = std::ffi::CString::new(root.join("late-fifo").as_os_str().as_encoded_bytes()).unwrap();
                            assert_eq!(unsafe { libc::mkfifo(fifo.as_ptr(), 0o600) }, 0);
                        }
                        _ => unreachable!(),
                    }
                    assert!(check_package_pins(&pins).is_err(), "{name}/{cc}/{relative}/{mutation}");
                    assert_eq!(pins, before);
                }
            }
        }
    }
    let root = crate::tests::dir("required-inputs");
    let file = root.join("file");
    fs::write(&file, b"input").unwrap();
    let empty = root.join("empty");
    fs::create_dir(&empty).unwrap();
    let nonempty = root.join("nonempty");
    fs::create_dir(&nonempty).unwrap();
    fs::write(nonempty.join("member"), b"input").unwrap();
    symlink(&file, root.join("file-link")).unwrap();
    symlink(&nonempty, root.join("directory-link")).unwrap();
    assert!(required_package_input(&file, false).is_ok());
    assert!(required_package_input(&nonempty, true).is_ok());
    for (path, directory) in [(root.join("absent"), false), (root.join("absent-dir"), true),
        (empty.clone(), true), (empty, false), (file, true),
        (root.join("file-link"), false), (root.join("directory-link"), true),
        (root.join("directory-link/member"), false)] {
        assert!(required_package_input(&path, directory).is_err(), "{}", path.display());
    }
}

#[test]
#[cfg(unix)]
fn package_evidence_rejects_mutation_without_observed_rebaseline() {
    use std::os::unix::fs::PermissionsExt;
    const ABC: &str = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    let source_root = crate::tests::dir("ledger-source");
    let source = source_root.join("source");
    fs::write(&source, b"abc").unwrap();
    let output = crate::tests::dir("ledger-positive");
    let mut evidence = PackageEvidence::new(&output).unwrap();
    let value = json!({"independent":"saved bytes"});
    evidence.save("stage-plan.json", &value).unwrap();
    assert_eq!(fs::read(output.join("stage-plan.json")).unwrap(), serde_json::to_vec_pretty(&value).unwrap());
    assert_eq!(fs::metadata(output.join("stage-plan.json")).unwrap().permissions().mode() & 0o7777, 0o600);
    evidence.retain(&source, false).unwrap();
    let blob = format!("retained-by-sha256/{ABC}");
    assert_eq!(fs::read(output.join(&blob)).unwrap(), b"abc");
    assert_eq!(evidence.members[&blob], json!({"kind":"file","mode":384,"bytes":3,"sha256":ABC}));
    evidence.save("commands.json", &json!([{"name":"first"}])).unwrap();
    let index_mode = evidence.members["commands.json"]["mode"].clone();
    evidence.save("commands.json", &json!([{"name":"first"},{"name":"second"}])).unwrap();
    assert_eq!(evidence.members["commands.json"]["mode"], index_mode);
    assert_eq!(fs::read(output.join("commands.json")).unwrap(), serde_json::to_vec_pretty(&json!([{"name":"first"},{"name":"second"}])).unwrap());
    fs::write(output.join("feed/package.nupkg"), b"producer").unwrap();
    evidence.check().unwrap();
    let mut feed_pins = Vec::new();
    pin_package_path(&output.join("feed"), false, &mut evidence, "complete-feed", &mut feed_pins).unwrap();
    fs::write(output.join("feed/package.nupkg"), b"changed producer").unwrap();
    assert!(check_package_pins(&feed_pins).is_err());
    // This checks an intended-poststate boundary, NOT a concurrent actual-write interval.
    for mutation in ["exact", "bytes", "mode", "extra", "missing", "old-member"] {
        let output = crate::tests::dir("intended-delta");
        let mut evidence = PackageEvidence::new(&output).unwrap();
        evidence.write("previous.json", b"prior").unwrap();
        let frozen = evidence.members.clone();
        let mut intended = frozen.clone();
        intended.as_object_mut().unwrap().insert("new.bin".into(),
            json!({"kind":"file","mode":384,"bytes":3,"sha256":ABC}));
        if mutation != "missing" {
            fs::write(output.join("new.bin"), if mutation == "bytes" { b"bad" } else { b"abc" }).unwrap();
            fs::set_permissions(output.join("new.bin"), fs::Permissions::from_mode(if mutation == "mode" { 0o644 } else { 0o600 })).unwrap();
        }
        if mutation == "extra" { fs::write(output.join("unknown"), b"extra").unwrap(); }
        if mutation == "old-member" { fs::write(output.join("previous.json"), b"changed").unwrap(); }
        if mutation == "exact" {
            evidence.accept(intended.clone()).unwrap();
            assert_eq!(evidence.members, intended);
        } else {
            assert!(evidence.accept(intended).is_err());
            assert_eq!(evidence.members, frozen);
        }
    }
    for file in [blob.as_str(), "tool-pins.json", "stage-plan.json", "case-post-build-membership.json",
        "invalid-setting-build-negative-expected.json", "commands.json", "first-stdout.bin",
        "first-exit.json", "first-negative-accepted.json"] {
        for mutation in ["bytes", "mode", "delete", "rename", "extra"] {
            let output = crate::tests::dir("ledger-mutation");
            let mut evidence = PackageEvidence::new(&output).unwrap();
            evidence.retain(&source, false).unwrap();
            for saved in ["tool-pins.json", "stage-plan.json", "case-post-build-membership.json",
                "invalid-setting-build-negative-expected.json", "first-stdout.bin", "first-exit.json", "first-negative-accepted.json"] {
                evidence.save(saved, &json!({"trusted":saved})).unwrap();
            }
            let commands = vec![json!({"name":"first"}), json!({"name":"second"})];
            evidence.save("commands.json", &json!(commands)).unwrap();
            check_command_index(&output, &commands).unwrap();
            let frozen = evidence.members.clone();
            let path = output.join(file);
            match mutation {
                "bytes" => fs::write(&path, b"corrupt").unwrap(),
                "mode" => fs::set_permissions(&path, fs::Permissions::from_mode(0o644)).unwrap(),
                "delete" => fs::remove_file(&path).unwrap(),
                "rename" => fs::rename(&path, path.with_extension("renamed")).unwrap(),
                "extra" => { fs::write(output.join("retained-by-sha256/unknown"), b"unknown").unwrap(); }
                _ => unreachable!(),
            }
            let actual = package_snapshot(&output, false).unwrap();
            assert!(evidence.check().is_err(), "{file}/{mutation}");
            assert!(evidence.save("new.json", &json!({"must":"not write"})).is_err());
            assert!(evidence.retain(&source, false).is_err());
            assert_eq!(evidence.members, frozen);
            assert_eq!(package_snapshot(&output, false).unwrap(), actual, "must not heal {file}/{mutation}");
        }
    }
    for changed in [json!([{"name":"second"},{"name":"first"}]), json!([{"name":"first"}]),
        json!([{"name":"first"},{"name":"second"},{"name":"unknown"}])] {
        let output = crate::tests::dir("index-mutation");
        let mut evidence = PackageEvidence::new(&output).unwrap();
        let commands = vec![json!({"name":"first"}), json!({"name":"second"})];
        evidence.save("commands.json", &json!(commands)).unwrap();
        let frozen = evidence.members.clone();
        fs::write(output.join("commands.json"), serde_json::to_vec_pretty(&changed).unwrap()).unwrap();
        assert!(check_command_index(&output, &commands).is_err());
        assert!(evidence.save("commands.json", &json!(commands)).is_err());
        assert_eq!(evidence.members, frozen);
        assert_eq!(read_json(&output.join("commands.json")), changed);
    }
    for member in ["unknown.txt", "unknown-directory", "regular.log", "previous.log", "future.log", "current.log/nested"] {
        let output = crate::tests::dir("unknown-evidence");
        let mut evidence = PackageEvidence::new(&output).unwrap();
        let frozen = evidence.members.clone();
        if member == "unknown-directory" { fs::create_dir(output.join(member)).unwrap(); }
        else {
            fs::create_dir_all(output.join(member).parent().unwrap()).unwrap();
            fs::write(output.join(member), b"unknown").unwrap();
        }
        assert!(evidence.check().is_err());
        assert!(evidence.save("new.json", &json!({})).is_err());
        assert!(evidence.retain(&source, false).is_err());
        assert!(evidence.after_capture("current").is_err());
        assert_eq!(evidence.members, frozen);
    }
    let nonempty = crate::tests::dir("nonempty-ledger");
    fs::write(nonempty.join("existing"), b"not empty").unwrap();
    assert!(PackageEvidence::new(&nonempty).is_err());
    assert_eq!(fs::read(nonempty.join("existing")).unwrap(), b"not empty");
}

#[test]
#[cfg(unix)]
fn package_capture_freezes_expected_index_and_prior_receipts() {
    for name in ["missing-analyzer-build", "invalid-setting-build"] {
        let mut healthy = NegativeCommand::new(name);
        healthy.script("printf healthy; exit 0");
        healthy.run("first", false, 5).unwrap();
        let first = healthy.commands[0].clone();
        let raw = fs::read(healthy.out.join("first-stdout.bin")).unwrap();
        healthy.run("second", false, 5).unwrap();
        assert_eq!(healthy.commands.len(), 2);
        assert_eq!(healthy.commands[0], first);
        assert_eq!(fs::read(healthy.out.join("first-stdout.bin")).unwrap(), raw);
        assert_eq!(read_json(&healthy.out.join("commands.json")), json!(healthy.commands));
        healthy.evidence.check().unwrap();
        // Freeze real accepted negative receipts as well as the healthy command receipts.
        for suffix in ["negative-expected.json", "negative-accepted.json", "stdout.bin", "exit.json"] {
            let mut f = NegativeCommand::new(name);
            f.script("/bin/cat \"$INPUT\"; exit 1");
            f.run(name, true, 5).unwrap();
            let frozen = f.evidence.members.clone();
            let commands = f.commands.clone();
            let path = f.out.join(format!("{name}-{suffix}"));
            fs::write(&path, b"changed accepted receipt").unwrap();
            f.script("printf must-not-run; exit 0");
            assert!(f.run("later", false, 5).is_err());
            assert!(!f.out.join("later-attempt.json").exists());
            assert_eq!(fs::read(path).unwrap(), b"changed accepted receipt");
            assert_eq!(f.evidence.members, frozen);
            assert_eq!(f.commands, commands);
        }
        for file in ["stage-plan.json", "first-stdout.bin", "first-exit.json", "commands.json"] {
            let mut f = NegativeCommand::new(name);
            f.evidence.save("stage-plan.json", &json!({"trusted":true})).unwrap();
            f.script("printf healthy; exit 0");
            f.run("first", false, 5).unwrap();
            let frozen = f.evidence.members.clone();
            let commands = f.commands.clone();
            fs::write(f.out.join(file), b"tampered before invocation").unwrap();
            let corrupted = package_snapshot(&f.out, false).unwrap();
            assert!(f.run(name, true, 5).is_err());
            assert_eq!(f.commands, commands);
            assert_eq!(f.evidence.members, frozen);
            assert_eq!(package_snapshot(&f.out, false).unwrap(), corrupted);
            assert!(!f.out.join(format!("{name}-attempt.json")).exists());
            assert!(!f.out.join("result.json").exists());
        }
        for mutation in ["expected", "index", "prior-receipt", "unknown", "previous-log", "future-log",
            "regular-current-log", "nested-current-log", "case-input", "healthy-output"] {
            let mut f = NegativeCommand::new(name);
            f.script("printf healthy; exit 0");
            f.run("first", false, 5).unwrap();
            let healthy_output = f.root.join("healthy-output");
            fs::write(&healthy_output, b"pinned output").unwrap();
            let mut pins = Vec::new();
            pin_package_path(&healthy_output, false, &mut f.evidence, "healthy-output", &mut pins).unwrap();
            let frozen = f.evidence.members.clone();
            let action = match mutation {
                "expected" => format!("printf tampered > \"$OUTPUT/{name}-negative-expected.json\""),
                "index" => "printf tampered > \"$OUTPUT/commands.json\"".into(),
                "prior-receipt" => "printf tampered > \"$OUTPUT/first-exit.json\"".into(),
                "unknown" => "printf unknown > \"$OUTPUT/unknown\"".into(),
                "previous-log" => "printf changed > \"$OUTPUT/first.log\"".into(),
                "future-log" => "printf unknown > \"$OUTPUT/future.log\"".into(),
                "regular-current-log" => format!("printf unknown > \"$OUTPUT/{name}.log\""),
                "nested-current-log" => format!("/bin/mkdir \"$OUTPUT/{name}.log\"; printf unknown > \"$OUTPUT/{name}.log/nested\""),
                "case-input" => "printf changed > \"$CASE/Program.cs\"".into(),
                "healthy-output" => format!("printf changed > '{}'", healthy_output.display()),
                _ => unreachable!(),
            };
            f.script(&format!("/bin/cat \"$INPUT\"\n{action}\nexit 1"));
            let result = f.run(name, true, 5);
            if mutation == "healthy-output" {
                // The command checks negative inputs; the stage owner checks earlier output pins.
                result.unwrap();
                assert!(check_package_pins(&pins).is_err());
            } else {
                assert!(result.is_err(), "{mutation}");
                assert!(!f.out.join(format!("{name}-negative-accepted.json")).exists());
                if mutation != "case-input" {
                    // after_capture must not adopt child mutations into the prior trusted map.
                    for (file, member) in frozen.as_object().unwrap() {
                        if file != "commands.json" {
                            assert_eq!(f.evidence.members.get(file), Some(member));
                        }
                    }
                    // The pending second index entry was intentionally saved BEFORE launch.
                    let pending = serde_json::to_vec_pretty(&f.commands).unwrap();
                    assert_eq!(f.evidence.members["commands.json"], json!({"kind":"file",
                        "mode":384,"bytes":pending.len(),"sha256":sha(&pending)}));
                }
            }
            assert_eq!(fs::read(f.out.join(format!("{name}-stdout.bin"))).unwrap(), f.transcript.as_bytes());
            assert_eq!(fs::read(f.out.join(format!("{name}-stderr.bin"))).unwrap(), b"");
            assert_eq!(read_json(&f.out.join(format!("{name}-exit.json")))["exit_code"], 1);
            assert!(f.out.join(format!("{name}-attempt.json")).is_file());
            assert_eq!(f.commands.len(), 2);
            assert!(!f.out.join("result.json").exists());
        }
    }
}

#[test]
#[cfg(unix)]
fn restored_consumer_state_is_checked_before_every_build() {
    use std::os::unix::fs::{PermissionsExt, symlink};
    for role in ["consumer-build", "missing-analyzer-build", "invalid-setting-build"] {
        for mutation in ["unchanged", "bytes", "member", "mode", "delete", "link", "special"] {
            let negative = role != "consumer-build";
            let mut f = NegativeCommand::new(if role == "missing-analyzer-build" {
                "missing-analyzer-build"
            } else { "invalid-setting-build" });
            let dir = f.project.parent().unwrap().to_path_buf();
            let props = dir.join("obj/Consumer.csproj.nuget.g.props");
            fs::create_dir_all(props.parent().unwrap()).unwrap();
            fs::write(&props, b"<Project />").unwrap();
            fs::set_permissions(&props, fs::Permissions::from_mode(0o644)).unwrap();
            let restored = f.evidence.retain(&dir, false).unwrap();
            f.evidence.save("owned-post-restore-membership.json", &restored).unwrap();
            let marker = f.root.join("BUILD_STARTED");
            f.env.push(("MARKER".into(), marker.display().to_string()));
            f.script(if negative {
                "printf started > \"$MARKER\"; /bin/cat \"$INPUT\"; exit 1"
            } else { "printf started > \"$MARKER\"; printf healthy; exit 0" });
            match mutation {
                "unchanged" => (),
                "bytes" => fs::write(&props, b"<Project Changed='true' />").unwrap(),
                "member" => fs::write(dir.join("obj/Consumer.csproj.injected.props"), b"injected").unwrap(),
                "mode" => fs::set_permissions(&props, fs::Permissions::from_mode(0o600)).unwrap(),
                "delete" => fs::remove_file(&props).unwrap(),
                "link" => {
                    fs::remove_file(&props).unwrap();
                    symlink(f.root.join("transcript"), &props).unwrap();
                }
                "special" => {
                    use std::ffi::CString;
                    use std::os::unix::ffi::OsStrExt;
                    fs::remove_file(&props).unwrap();
                    let name = CString::new(props.as_os_str().as_bytes()).unwrap();
                    assert_eq!(unsafe { libc::mkfifo(name.as_ptr(), 0o600) }, 0);
                }
                _ => unreachable!(),
            }
            let result = command_with_evidence(&f.root, &f.out, &mut f.evidence, &mut f.commands,
                role, vec!["build".into(), f.project.display().to_string(), "--no-restore".into()],
                if negative { Some("owned literal diagnostic") } else { None }, &f.env, 5,
                Some((&dir, &restored)));
            assert_eq!(read_json(&f.out.join("owned-post-restore-membership.json")), restored);
            if mutation == "unchanged" {
                assert_eq!(result.unwrap(), if negative { f.transcript.clone() } else { "healthy".into() });
                assert_eq!(fs::read(&marker).unwrap(), b"started");
                assert!(f.out.join(format!("{role}-attempt.json")).is_file());
                assert_eq!(f.commands[0]["exit_code"], if negative { 1 } else { 0 });
            } else {
                let error = result.unwrap_err().to_string();
                assert!(error.contains(if matches!(mutation, "link" | "special") {
                    "package fence"
                } else { "Restored consumer pre-build state changed" }), "{role}/{mutation}: {error}");
                assert!(!marker.exists(), "{role}/{mutation}");
                for suffix in ["attempt.json", "group.json", "exit.json", "stdout.bin", "stderr.bin", "negative-accepted.json"] {
                    assert!(!f.out.join(format!("{role}-{suffix}")).exists(), "{role}/{mutation}/{suffix}");
                }
                assert_eq!(f.commands.len(), 1);
                assert!(f.commands[0]["exit_code"].is_null());
                assert_eq!(read_json(&f.out.join("commands.json")), json!(f.commands));
                assert!(!f.out.join("result.json").exists());
            }
            f.evidence.check().unwrap();
        }
    }
}
