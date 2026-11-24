#![cfg(unix)]
mod common;
use serde_json::{Value, json};
use std::{
    fs,
    io::{Read, Write},
    os::unix::fs::PermissionsExt,
    path::{Path, PathBuf},
    process::{Command, Output},
    sync::atomic::{AtomicU64, Ordering},
};
use zip::{ZipArchive, ZipWriter, write::SimpleFileOptions};
const RUNTIME: &str = "System.Text.Xml";
const GENERATOR: &str = "System.Text.Xml.SourceGeneration";

fn dir() -> PathBuf {
    static NEXT: AtomicU64 = AtomicU64::new(0);
    let p = std::env::temp_dir().join(format!(
        "stx-cli-test-{}-{}",
        std::process::id(),
        NEXT.fetch_add(1, Ordering::Relaxed)
    ));
    fs::create_dir(&p).unwrap();
    p
}
fn package(root: &Path, name: &str, configuration: &str) {
    let dll = if name == GENERATOR {
        format!("analyzers/dotnet/cs/{name}.dll")
    } else {
        format!("lib/net10.0/{name}.dll")
    };
    let description = if name == GENERATOR {
        "Source generator for System.Text.Xml contracts."
    } else {
        "XML-first serialization with cached and generated contracts."
    };
    let mut zip = ZipWriter::new(fs::File::create(root.join(format!("{name}.nupkg"))).unwrap());
    let fixture = format!("{configuration}-{name}");
    for(path,bytes)in[(dll,fixture.as_bytes()),("README.md".into(),b"fixture readme".as_slice()),(format!("{name}.nuspec"),format!("<package xmlns=\"urn:nuget\"><metadata><readme>README.md</readme><repository type=\"git\" url=\"https://github.com/ChaseDRedmon/System.Text.Xml\"/><description>{description}</description></metadata></package>").as_bytes())] {
        zip.start_file(path,SimpleFileOptions::default()).unwrap();zip.write_all(bytes).unwrap();
    }
    zip.finish().unwrap();
    let built = root
        .join("src")
        .join(name)
        .join("bin")
        .join(configuration)
        .join("net10.0");
    fs::create_dir_all(&built).unwrap();
    fs::write(built.join(format!("{name}.dll")), fixture).unwrap();
}
fn setup(pc: &str) -> PathBuf {
    let root = dir();
    common::package_inputs(&root, pc);
    package(&root, RUNTIME, pc);
    package(&root, GENERATOR, pc);
    fs::write(root.join("runtime.json"),serde_json::to_vec(&json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Disable"}})).unwrap()).unwrap();
    for (analyzer, name) in [
        (true, "assets-positive.json"),
        (false, "assets-negative.json"),
    ] {
        let mut libraries = json!({"System.Text.Xml/0.0.0-local":{}});
        if analyzer {
            libraries.as_object_mut().unwrap().insert(
                "System.Text.Xml.SourceGeneration/0.0.0-local".into(),
                json!({}),
            );
        }
        let sources = std::collections::BTreeMap::from([(
            root.join("output/feed").display().to_string(),
            json!({}),
        )]);
        fs::write(root.join(name),serde_json::to_vec(&json!({"libraries":libraries,"project":{"restore":{"sources":sources,"frameworks":{"net10.0":{"projectReferences":{}}}}}})).unwrap()).unwrap();
    }
    // Fake generated artifacts only; these stubs are not compiled or executed as C#.
    let generated = root.join("generated");
    fs::create_dir(&generated).unwrap();
    for (name, source) in [
        (
            "PackageContext",
            "partial class PackageContext {\nRecordInfo\n}",
        ),
        (
            "PackageNamedDefaultContext",
            "partial class PackageNamedDefaultContext {\nprotected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { DictionaryKeyPolicy = global::System.Text.Xml.XmlNamingPolicy.SnakeCaseLower };\n}",
        ),
        (
            "PackageNamedMetadataContext",
            "partial class PackageNamedMetadataContext {\nprotected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { DictionaryKeyPolicy = global::System.Text.Xml.XmlNamingPolicy.SnakeCaseLower };\n}",
        ),
        (
            "PackageLayoutDefaultContext",
            "partial class PackageLayoutDefaultContext {\nprotected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true };\nnew global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;\n}",
        ),
        (
            "PackageLayoutMetadataContext",
            "partial class PackageLayoutMetadataContext {\nprotected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true };\nnew global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;\n}",
        ),
        (
            "PackageFormatDefaultContext",
            "partial class PackageFormatDefaultContext {\nprotected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\\t', IndentSize = 1, NewLine = \"\\r\\n\" };\nnew global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;\n}",
        ),
        (
            "PackageFormatMetadataContext",
            "partial class PackageFormatMetadataContext {\nprotected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\\t', IndentSize = 1, NewLine = \"\\r\\n\" };\nnew global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;\n}",
        ),
    ] {
        let hint: String = name.encode_utf16().map(|c| format!("{c:04X}")).collect();
        fs::write(generated.join(format!("{hint}.XmlSerializer.g.cs")), source).unwrap();
    }
    let script = r#"#!/bin/sh
if [ "$MOCK_BAD_UTF8" = 1 ]; then printf '\377'; exit 0; fi
if [ "$MOCK_LOG_FAIL" = 1 ]; then /bin/mkdir "$MOCK_ROOT/output/pack-System.Text.Xml.log"; fi
case "$1" in
 pack)
  case "$2" in *SourceGeneration.csproj) name=System.Text.Xml.SourceGeneration;; *) name=System.Text.Xml;; esac
  /bin/cp "$MOCK_ROOT/$name.nupkg" "$MOCK_ROOT/output/feed/$name.0.0.0-local.nupkg";;
 restore)
  directory="${2%/*}"; /bin/mkdir -p "$directory/obj"
  case "$directory" in *missing-analyzer) assets=assets-negative.json;; *) assets=assets-positive.json;; esac
  /bin/cp "$MOCK_ROOT/$assets" "$directory/obj/project.assets.json";;
 build)
  directory="${2%/*}"; configuration=Release
  while [ "$#" -gt 0 ]; do if [ "$1" = -c ]; then configuration="$2"; shift; fi; shift; done
  binary="$directory/bin/$configuration/net10.0"; /bin/mkdir -p "$binary"
  case "$directory" in
   *missing-analyzer|*invalid-setting)
    if [ "$MOCK_LEAK" = selected ]; then case "$directory" in *"$MOCK_LEAK_TARGET") printf leak > "$binary/Consumer.dll";; esac; fi
    if [ "$MOCK_LEAK" = opposite ]; then case "$configuration" in Release) other=Debug;; *) other=Release;; esac; /bin/mkdir -p "$directory/bin/$other/net10.0"; printf control > "$directory/bin/$other/net10.0/Consumer.dll"; fi
    case "$directory" in
     *missing-analyzer)
      for entry in '609 PackageContext' '619 PackageNamedDefaultContext' '622 PackageNamedMetadataContext' '640 PackageLayoutDefaultContext' '643 PackageLayoutMetadataContext' '647 PackageFormatDefaultContext' '650 PackageFormatMetadataContext'; do
       set -- $entry
       printf "%s/Program.cs(%s,22): error CS0534: '%s' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)' [%s/Consumer.csproj]\n" "$directory" "$1" "$2" "$directory"
      done;;
     *)
      printf "%s/Program.cs(5,29): error STXG005: 'MaxDepth' must be an integer constant from 1 through 1024. [%s/Consumer.csproj]\n" "$directory" "$directory"
      printf "%s/Program.cs(7,22): error CS0534: 'BadContext' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)' [%s/Consumer.csproj]\n" "$directory" "$directory";;
    esac
    exit 1;;
   *) printf fake > "$binary/Consumer.dll"; /bin/cp "$MOCK_ROOT/runtime.json" "$binary/Consumer.runtimeconfig.json"; if [ "$MOCK_NO_GENERATED" != 1 ]; then /bin/mkdir -p "$directory/obj/generated"; /bin/cp "$MOCK_ROOT/generated/"*.XmlSerializer.g.cs "$directory/obj/generated/"; fi;;
  esac;;
 *.dll) printf '%s\n' "$MOCK_MARKERS";;
 *) exit 92;;
esac
"#;
    fs::write(root.join("dotnet"), script).unwrap();
    fs::set_permissions(root.join("dotnet"), fs::Permissions::from_mode(0o755)).unwrap();
    root
}
fn alter_readme(root: &Path, name: &str, missing: bool) {
    let path = root.join(format!("{name}.nupkg"));
    let mut original = ZipArchive::new(fs::File::open(&path).unwrap()).unwrap();
    let mut entries = Vec::new();
    for i in 0..original.len() {
        let mut entry = original.by_index(i).unwrap();
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes).unwrap();
        let name = entry.name().unwrap().into_owned();
        if name == "README.md" {
            if missing {
                continue;
            }
            bytes = b"wrong readme".to_vec();
        }
        entries.push((name, bytes));
    }
    drop(original);
    let mut writer = ZipWriter::new(fs::File::create(path).unwrap());
    for (name, bytes) in entries {
        writer
            .start_file(name, SimpleFileOptions::default())
            .unwrap();
        writer.write_all(&bytes).unwrap();
    }
    writer.finish().unwrap();
}

#[test]
fn mock_cli_missing_or_wrong_readme_payload_stops_before_consumer() {
    for name in [RUNTIME, GENERATOR] {
        for missing in [false, true] {
            let root = setup("Release");
            alter_readme(&root, name, missing);
            let output = invoke(&root, "Release", "Release", &[]);
            assert!(!output.status.success());
            let error = String::from_utf8_lossy(&output.stderr);
            assert!(
                error.contains(if missing {
                    "exactly one root README.md"
                } else {
                    "Package readme differs"
                }),
                "{error}"
            );
            assert!(!root.join("output/consumer-restore-attempt.json").exists());
            assert!(!root.join("output/result.json").exists());
        }
    }
}

fn invoke(root: &Path, pc: &str, cc: &str, env: &[(&str, &str)]) -> Output {
    let markers = include_str!("../fixtures/consumer.cs")
        .lines()
        .filter_map(|line| line.trim().strip_prefix("Console.WriteLine(\""))
        .filter(|s| s.starts_with("PACKAGE_"))
        .map(|s| s.split('"').next().unwrap())
        .collect::<Vec<_>>()
        .join("\n");
    Command::new(env!("CARGO_BIN_EXE_stx-workflow"))
        .args([
            "--root",
            root.to_str().unwrap(),
            "verify-packages",
            root.join("output").to_str().unwrap(),
            "--configuration",
            pc,
            "--consumer-configuration",
            cc,
        ])
        .env("PATH", root)
        .env("MOCK_ROOT", root)
        .env("MOCK_MARKERS", markers)
        .envs(env.iter().copied())
        .output()
        .unwrap()
}
fn load(root: &Path, name: &str) -> Value {
    serde_json::from_slice(&fs::read(root.join("output").join(name)).unwrap()).unwrap()
}
#[test]
fn mock_cli_four_profiles_commands_and_selected_negative_dll_controls() {
    for pc in ["Release", "Debug"] {
        for cc in ["Release", "Debug"] {
            let root = setup(pc);
            let result = invoke(&root, pc, cc, &[("MOCK_LEAK", "opposite")]);
            assert!(
                result.status.success(),
                "{}",
                String::from_utf8_lossy(&result.stderr)
            );
            let result = load(&root, "result.json");
            assert_eq!(result["package_configuration"], pc);
            assert_eq!(result["consumer_configuration"], cc);
            let commands = result["commands"].as_array().unwrap();
            assert_eq!(commands.len(), 9);
            assert_eq!(commands.iter().filter(|c| c["exit_code"] == 0).count(), 7);
            assert_eq!(commands.iter().filter(|c| c["exit_code"] == 1).count(), 2);
            for c in commands {
                let argv = c["arguments"].as_array().unwrap();
                match c["name"].as_str().unwrap() {
                    name if name.starts_with("pack-") => {
                        assert!(argv.contains(&json!(pc)));
                        assert!(
                            argv.contains(&json!("--no-build"))
                                && argv.contains(&json!("--no-restore"))
                        );
                    }
                    name if name.ends_with("-build") => {
                        assert!(argv.contains(&json!(cc)) && argv.contains(&json!("--no-restore")));
                    }
                    "consumer-run" => assert!(
                        argv[0]
                            .as_str()
                            .unwrap()
                            .ends_with(&format!("/bin/{cc}/net10.0/Consumer.dll"))
                    ),
                    _ => {}
                }
            }
            for target in ["missing-analyzer", "invalid-setting"] {
                let root = setup(pc);
                let result = invoke(
                    &root,
                    pc,
                    cc,
                    &[("MOCK_LEAK", "selected"), ("MOCK_LEAK_TARGET", target)],
                );
                assert!(!result.status.success());
                assert!(
                    String::from_utf8_lossy(&result.stderr)
                        .contains(&format!("Rejected consumer produced a DLL: {target}"))
                );
                assert!(!root.join("output/result.json").exists());
            }
        }
    }
}
#[test]
fn mock_cli_missing_selected_payload_does_not_fall_back() {
    let root = setup("Debug");
    let result = invoke(&root, "Release", "Release", &[]);
    assert!(!result.status.success());
    assert!(!root.join("output/consumer-restore-attempt.json").exists());
    assert!(!root.join("output/result.json").exists());
}
#[test]
fn mock_cli_runtime_rejection_precedes_generated_source_and_execution() {
    let canonical = json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.8"},"rollForward":"Disable"}});
    let mut variants = vec![json!(null), json!([])];
    for value in [
        json!(null),
        json!(false),
        json!([]),
        json!("invalid"),
        json!(1),
    ] {
        variants.push(json!({"runtimeOptions":value}));
        let mut bad = canonical.clone();
        bad["runtimeOptions"]["framework"] = value;
        variants.push(bad);
    }
    for value in [json!([]), json!(null), json!(false)] {
        let mut bad = canonical.clone();
        bad["runtimeOptions"]["frameworks"] = value;
        variants.push(bad);
    }
    for (key, value) in [("name", "Other.Framework"), ("version", "10.0.0")] {
        let mut bad = canonical.clone();
        bad["runtimeOptions"]["framework"][key] = json!(value);
        variants.push(bad);
    }
    let mut bad = canonical.clone();
    bad["runtimeOptions"]
        .as_object_mut()
        .unwrap()
        .remove("rollForward");
    variants.push(bad);
    let mut bad = canonical;
    bad["runtimeOptions"]["rollForward"] = json!("Minor");
    variants.push(bad);
    assert_eq!(variants.len(), 19);
    for cc in ["Release", "Debug"] {
        for runtime in &variants {
            let root = setup("Release");
            fs::write(
                root.join("runtime.json"),
                serde_json::to_vec(runtime).unwrap(),
            )
            .unwrap();
            let result = invoke(&root, "Release", cc, &[("MOCK_NO_GENERATED", "1")]);
            assert!(!result.status.success());
            assert!(
                String::from_utf8_lossy(&result.stderr)
                    .contains("Unexpected consumer runtime configuration")
            );
            assert!(!root.join("output/consumer-run-attempt.json").exists());
            assert!(
                !root
                    .join("output/missing-analyzer-restore-attempt.json")
                    .exists()
            );
            let commands = load(&root, "commands.json");
            let commands = commands.as_array().unwrap();
            assert_eq!(commands.len(), 4);
            assert!(commands.iter().all(|c| c["exit_code"] == 0));
            let work = fs::read_to_string(root.join("output/work-directory.txt")).unwrap();
            assert!(
                !Path::new(work.trim())
                    .join("consumer/obj/generated")
                    .exists()
            );
            assert!(!Path::new(work.trim()).join("missing-analyzer").exists());
        }
    }
}
#[test]
fn mock_cli_invalid_utf8_keeps_raw_terminal_and_index_before_decode() {
    let root = setup("Release");
    let result = invoke(&root, "Release", "Release", &[("MOCK_BAD_UTF8", "1")]);
    assert!(!result.status.success());
    assert_eq!(
        fs::read(root.join("output/pack-System.Text.Xml-stdout.bin")).unwrap(),
        vec![255]
    );
    let terminal = load(&root, "pack-System.Text.Xml-exit.json");
    assert_eq!(terminal["exit_code"], 0);
    assert_eq!(terminal["streams_complete"], true);
    assert_eq!(load(&root, "commands.json")[0]["exit_code"], 0);
    assert!(!root.join("output/pack-System.Text.Xml.log").exists());
    assert!(!root.join("output/result.json").exists());
}
