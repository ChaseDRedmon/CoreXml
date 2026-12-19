#![cfg(unix)]
mod common;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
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
    let dlls: Vec<(String, &str)> = if name == GENERATOR {
        vec![(format!("analyzers/dotnet/cs/{name}.dll"), "net10.0")]
    } else {
        vec![
            (format!("lib/net10.0/{name}.dll"), "net10.0"),
            (format!("lib/net11.0/{name}.dll"), "net11.0"),
            ("analyzers/dotnet/cs/System.Text.Xml.Analyzers.dll".into(), "netstandard2.0"),
            ("analyzers/dotnet/cs/System.Text.Xml.CodeFixes.dll".into(), "netstandard2.0"),
        ]
    };
    let description = if name == GENERATOR {
        "Source generator for System.Text.Xml contracts."
    } else {
        "XML-first serialization with cached and generated contracts."
    };
    let mut zip = ZipWriter::new(fs::File::create(root.join(format!("{name}.nupkg"))).unwrap());
    // Deliberately non-runtime mock DLL bytes, not a compiled package consumer.
    let fixture = format!("{configuration}-{name}");
    for (dll, _) in &dlls {
        zip.start_file(dll, SimpleFileOptions::default()).unwrap();
        zip.write_all(fixture.as_bytes()).unwrap();
    }
    for(path,bytes)in[("README.md".into(),b"fixture readme".as_slice()),(format!("{name}.nuspec"),format!("<package xmlns=\"urn:nuget\"><metadata><id>{name}</id><version>0.0.0-local</version><readme>README.md</readme><repository type=\"git\" url=\"https://github.com/ChaseDRedmon/System.Text.Xml\"/><description>{description}</description></metadata></package>").as_bytes())] {
        zip.start_file(path,SimpleFileOptions::default()).unwrap();zip.write_all(bytes).unwrap();
    }
    if name == RUNTIME {
        zip.start_file("DOTNET-LICENSE.txt", SimpleFileOptions::default()).unwrap();
        zip.write_all(&fs::read(root.join("src/System.Text.Xml/DOTNET-LICENSE.txt")).unwrap()).unwrap();
    }
    zip.finish().unwrap();
    for (dll, tfm) in &dlls {
        if *tfm == "netstandard2.0" {
            let file_name = Path::new(dll).file_name().unwrap();
            let built = root
                .join("src/System.Text.Xml.CodeFixes/bin")
                .join(configuration)
                .join(tfm);
            fs::create_dir_all(&built).unwrap();
            fs::write(built.join(file_name), &fixture).unwrap();
            continue;
        }
        let built = root
            .join("src")
            .join(name)
            .join("bin")
            .join(configuration)
            .join(tfm);
        fs::create_dir_all(&built).unwrap();
        fs::write(built.join(format!("{name}.dll")), &fixture).unwrap();
    }
}
fn setup(pc: &str) -> PathBuf {
    let root = dir();
    common::package_inputs(&root, pc);
    package(&root, RUNTIME, pc);
    package(&root, GENERATOR, pc);
    fs::write(root.join("runtime.json"),serde_json::to_vec(&json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Disable"}})).unwrap()).unwrap();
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
  version=0.0.0-local
  for arg in "$@"; do case "$arg" in -p:PackageVersion=*) version="${arg#*=}";; esac; done
  printf '%s\n' "$@" >> "$MOCK_ROOT/pack-argv.txt"
  /bin/cp "$MOCK_ROOT/$name.nupkg" "$MOCK_ROOT/output/feed/$name.$version.nupkg";;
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
      for entry in '631 PackageContext' '641 PackageNamedDefaultContext' '644 PackageNamedMetadataContext' '662 PackageLayoutDefaultContext' '665 PackageLayoutMetadataContext' '669 PackageFormatDefaultContext' '672 PackageFormatMetadataContext'; do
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
fn rewrite_nuspec(root: &Path, name: &str, from: &str, to: &str) {
    let path = root.join(format!("{name}.nupkg"));
    let mut original = ZipArchive::new(fs::File::open(&path).unwrap()).unwrap();
    let mut entries = Vec::new();
    for i in 0..original.len() {
        let mut entry = original.by_index(i).unwrap();
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes).unwrap();
        let entry_name = entry.name().unwrap().into_owned();
        if entry_name == format!("{name}.nuspec") {
            let xml = String::from_utf8(bytes).unwrap();
            assert!(xml.contains(from));
            bytes = xml.replace(from, to).into_bytes();
        }
        entries.push((entry_name, bytes));
    }
    drop(original);
    let mut writer = ZipWriter::new(fs::File::create(path).unwrap());
    for (name, bytes) in entries {
        writer.start_file(name, SimpleFileOptions::default()).unwrap();
        writer.write_all(&bytes).unwrap();
    }
    writer.finish().unwrap();
}

fn preview_setup(stale_assets: bool) -> PathBuf {
    let root = setup("Release");
    for name in [RUNTIME, GENERATOR] {
        rewrite_nuspec(&root, name, "<version>0.0.0-local</version>", "<version>0.1.0-preview.1</version>");
    }
    if !stale_assets {
        for name in ["assets-positive.json", "assets-negative.json"] {
            let path = root.join(name);
            let text = fs::read_to_string(&path).unwrap().replace("/0.0.0-local", "/0.1.0-preview.1");
            fs::write(path, text).unwrap();
        }
    }
    root
}

#[test]
fn mock_cli_identity_rejections_precede_consumer_for_both_packages() {
    for name in [RUNTIME, GENERATOR] {
        let identity = format!("<id>{name}</id><version>0.0.0-local</version>");
        for bad in [String::new(), "<version>0.0.0-local</version>".into(),
            format!("<id>{name}</id>"), "<id>Wrong</id><version>0.0.0-local</version>".into(),
            format!("<id>{name}</id><version>0.1.0-preview.1</version>"),
            format!("{identity}<id>{name}</id>"), format!("{identity}<version>0.0.0-local</version>")] {
            let root = setup("Release");
            rewrite_nuspec(&root, name, &identity, &bad);
            let output = invoke(&root, "Release", "Release", &[]);
            assert!(!output.status.success());
            assert!(String::from_utf8_lossy(&output.stderr).contains("exactly the selected id and version"));
            assert!(!root.join("output/consumer-restore-attempt.json").exists());
            assert!(!root.join("output/result.json").exists());
        }
    }
}

#[test]
fn mock_cli_package_version_rejects_before_output() {
    for options in [vec!["--package-version"], vec!["--package-version", "0.0.0-local"],
        vec!["--package-version", "0.1.0-preview.01"],
        vec!["--package-version", "0.1.0-preview.1", "--package-version", "0.1.0-preview.1"]] {
        let root = setup("Release");
        let output = invoke_options(&root, "Release", "Release", &[], &options);
        assert!(!output.status.success());
        assert!(String::from_utf8_lossy(&output.stderr).contains("--package-version"));
        assert!(!root.join("output").exists());
        assert!(!root.join("pack-argv.txt").exists());
    }
}

#[test]
fn mock_cli_preview_version_flows_and_stale_assets_stop_dependents() {
    for stale in [false, true] {
        let root = preview_setup(stale);
        let output = invoke_options(&root, "Release", "Release", &[], &["--package-version", "0.1.0-preview.1"]);
        let argv = fs::read_to_string(root.join("pack-argv.txt")).unwrap();
        let expected_argv = [RUNTIME, GENERATOR].into_iter().flat_map(|name| vec![
            "pack".to_string(), root.join("src").join(name).join(format!("{name}.csproj")).display().to_string(),
            "-c".into(), "Release".into(), "--no-build".into(), "--no-restore".into(), "-o".into(),
            root.join("output/feed").display().to_string(), "-p:Version=0.1.0-preview.1".into(),
            "-p:PackageVersion=0.1.0-preview.1".into()
        ]).collect::<Vec<_>>();
        assert_eq!(argv.lines().collect::<Vec<_>>(), expected_argv.iter().map(String::as_str).collect::<Vec<_>>());
        assert_eq!(argv.lines().filter(|s| *s == "-p:Version=0.1.0-preview.1").count(), 2);
        assert_eq!(argv.lines().filter(|s| *s == "-p:PackageVersion=0.1.0-preview.1").count(), 2);
        for name in [RUNTIME, GENERATOR] {
            assert!(root.join(format!("output/feed/{name}.0.1.0-preview.1.nupkg")).is_file());
            assert!(!root.join(format!("output/feed/{name}.0.0.0-local.nupkg")).exists());
            let mut package = ZipArchive::new(fs::File::open(root.join(format!("output/feed/{name}.0.1.0-preview.1.nupkg"))).unwrap()).unwrap();
            let mut xml = String::new();
            package.by_name(&format!("{name}.nuspec")).unwrap().read_to_string(&mut xml).unwrap();
            assert!(xml.contains(&format!("<id>{name}</id><version>0.1.0-preview.1</version>")));
        }
        assert_eq!(load(&root, "stage-plan.json")["package_version"], "0.1.0-preview.1");
        if stale {
            assert!(!output.status.success());
            assert!(String::from_utf8_lossy(&output.stderr).contains("Unexpected restored dependency closure"));
            assert_eq!(load(&root, "commands.json").as_array().unwrap().len(), 3);
            for role in ["consumer-build", "consumer-run", "missing-analyzer-restore", "invalid-setting-restore"] {
                assert!(!root.join(format!("output/{role}-attempt.json")).exists());
            }
            assert!(!root.join("output/result.json").exists());
            continue;
        }
        assert!(output.status.success(), "{}", String::from_utf8_lossy(&output.stderr));
        let result = load(&root, "result.json");
        assert_eq!(result["package_version"], "0.1.0-preview.1");
        assert_eq!(result["commands"].as_array().unwrap().len(), 9);
        for package in result["packages"].as_array().unwrap() {
            assert_eq!(package["version"], "0.1.0-preview.1");
        }
        let work = fs::read_to_string(root.join("output/work-directory.txt")).unwrap();
        for role in ["consumer", "missing-analyzer", "invalid-setting"] {
            let project = Path::new(work.trim()).join(role);
            let xml = fs::read_to_string(project.join("Consumer.csproj")).unwrap();
            assert!(xml.contains("Include=\"System.Text.Xml\" Version=\"0.1.0-preview.1\""));
            assert_eq!(xml.contains("Include=\"System.Text.Xml.SourceGeneration\" Version=\"0.1.0-preview.1\""), role != "missing-analyzer");
            assert!(!xml.contains("0.0.0-local"));
            let hash = format!("{:x}", Sha256::digest(xml.as_bytes()));
            for phase in ["pre-restore", "post-restore"] {
                let manifest = load(&root, &format!("{role}-{phase}-membership.json"));
                assert_eq!(manifest["Consumer.csproj"]["sha256"], hash);
                assert_eq!(fs::read(root.join("output/retained-by-sha256").join(&hash)).unwrap(), xml.as_bytes());
            }
            let assets: Value = serde_json::from_slice(&fs::read(project.join("obj/project.assets.json")).unwrap()).unwrap();
            let mut keys = assets["libraries"].as_object().unwrap().keys().cloned().collect::<Vec<_>>();
            keys.sort();
            let mut expected = vec!["System.Text.Xml/0.1.0-preview.1".to_string()];
            if role != "missing-analyzer" { expected.push("System.Text.Xml.SourceGeneration/0.1.0-preview.1".into()); }
            expected.sort();
            assert_eq!(keys, expected);
        }
    }
}

fn alter_readme(root: &Path, name: &str, missing: bool) {
    alter_package_payload(root, name, "README.md", missing, b"wrong readme");
}

fn alter_package_payload(root: &Path, name: &str, payload: &str, missing: bool, replacement: &[u8]) {
    let path = root.join(format!("{name}.nupkg"));
    let mut original = ZipArchive::new(fs::File::open(&path).unwrap()).unwrap();
    let mut entries = Vec::new();
    for i in 0..original.len() {
        let mut entry = original.by_index(i).unwrap();
        let mut bytes = Vec::new();
        entry.read_to_end(&mut bytes).unwrap();
        let name = entry.name().unwrap().into_owned();
        if name == payload {
            if missing {
                continue;
            }
            bytes = replacement.to_vec();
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

#[test]
fn mock_cli_missing_linked_source_or_notice_stops_before_pack() {
    for &(relative, _) in common::LINKED_PACKAGE_INPUTS {
        let root = setup("Release");
        fs::remove_file(root.join(relative)).unwrap();
        let output = invoke(&root, "Release", "Release", &[]);
        assert!(!output.status.success(), "accepted missing {relative}");
        assert!(!root.join("pack-argv.txt").exists());
        assert!(!root.join("output/pack-System.Text.Xml-attempt.json").exists());
        assert!(!root.join("output/commands.json").exists());
        assert!(!root.join("output/consumer-restore-attempt.json").exists());
        assert!(!root.join("output/result.json").exists());
    }
}

#[test]
fn mock_cli_missing_or_wrong_core_notice_payload_stops_before_consumer() {
    for missing in [false, true] {
        let root = setup("Release");
        alter_package_payload(&root, RUNTIME, "DOTNET-LICENSE.txt", missing, b"wrong notice");
        let output = invoke(&root, "Release", "Release", &[]);
        assert!(!output.status.success());
        let error = String::from_utf8_lossy(&output.stderr);
        assert!(error.contains(if missing {
            "exactly one root DOTNET-LICENSE.txt"
        } else {
            "Core package MIT notice differs"
        }), "{error}");
        assert_eq!(load(&root, "commands.json").as_array().unwrap().len(), 1);
        assert!(!root.join("output/pack-System.Text.Xml.SourceGeneration-attempt.json").exists());
        assert!(!root.join("output/consumer-restore-attempt.json").exists());
        assert!(!root.join("output/result.json").exists());
    }
}

#[test]
fn mock_cli_core_notice_must_match_both_source_notices() {
    for relative in [
        "src/System.Text.Xml/DOTNET-LICENSE.txt",
        "src/System.Text.Xml/Internal/Reader/DOTNET-LICENSE.txt",
    ] {
        let root = setup("Release");
        fs::write(root.join(relative), b"wrong source notice").unwrap();
        let output = invoke(&root, "Release", "Release", &[]);
        assert!(!output.status.success());
        let error = String::from_utf8_lossy(&output.stderr);
        assert!(error.contains("Core package MIT notice differs"), "{error}");
        assert_eq!(load(&root, "commands.json").as_array().unwrap().len(), 1);
        assert!(!root.join("output/pack-System.Text.Xml.SourceGeneration-attempt.json").exists());
        assert!(!root.join("output/consumer-restore-attempt.json").exists());
        assert!(!root.join("output/result.json").exists());
    }
}

fn invoke(root: &Path, pc: &str, cc: &str, env: &[(&str, &str)]) -> Output {
    invoke_options(root, pc, cc, env, &[])
}
fn invoke_options(root: &Path, pc: &str, cc: &str, env: &[(&str, &str)], options: &[&str]) -> Output {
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
        .args(options)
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
                        let package = c["name"].as_str().unwrap().strip_prefix("pack-").unwrap();
                        assert_eq!(c["arguments"], json!([
                            "pack", root.join("src").join(package).join(format!("{package}.csproj")).display().to_string(),
                            "-c", pc, "--no-build", "--no-restore", "-o",
                            root.join("output/feed").display().to_string(), "-p:PackageVersion=0.0.0-local"
                        ]));
                        assert!(argv.contains(&json!(pc)));
                        assert!(argv.contains(&json!("-p:PackageVersion=0.0.0-local")));
                        assert!(!argv.iter().any(|a| a.as_str().unwrap().starts_with("-p:Version=")));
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
    let canonical = json!({"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.16"},"rollForward":"Disable"}});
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
