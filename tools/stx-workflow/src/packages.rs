use quick_xml::{Reader, events::Event};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    error::Error,
    fs,
    io::Read,
    path::{Path, PathBuf},
};
use zip::ZipArchive;

#[cfg(test)]
mod tests;

const VERSION: &str = "0.0.0-local";
const RUNTIME: &str = "System.Text.Xml";
const GENERATOR: &str = "System.Text.Xml.SourceGeneration";
const CONSUMER: &str = include_str!("../fixtures/consumer.cs");
const INVALID: &str = include_str!("../fixtures/invalid.cs");
fn require(ok: bool, message: impl Into<String>) -> Result<(), Box<dyn Error>> {
    if ok {
        Ok(())
    } else {
        Err(message.into().into())
    }
}
fn save(path: &Path, value: &Value) -> Result<(), Box<dyn Error>> {
    fs::write(path, serde_json::to_vec_pretty(value)?)?;
    Ok(())
}
fn sha(bytes: &[u8]) -> String {
    format!("{:x}", Sha256::digest(bytes))
}
fn configurations(args: &[String]) -> Result<(String, String), Box<dyn Error>> {
    require(
        !args.is_empty() && !args[0].starts_with('-'),
        "missing output directory",
    )?;
    let mut options = BTreeMap::new();
    let mut i = 1;
    while i < args.len() {
        let flag = &args[i];
        require(
            flag == "--configuration" || flag == "--consumer-configuration",
            format!("unknown option {flag}"),
        )?;
        let value = args
            .get(i + 1)
            .ok_or_else(|| format!("missing value for {flag}"))?;
        require(
            value == "Release" || value == "Debug",
            format!("invalid {flag}"),
        )?;
        require(
            options.insert(flag.as_str(), value.clone()).is_none(),
            format!("duplicate {flag}"),
        )?;
        i += 2;
    }
    Ok((
        options
            .remove("--configuration")
            .unwrap_or_else(|| "Release".into()),
        options
            .remove("--consumer-configuration")
            .unwrap_or_else(|| "Release".into()),
    ))
}
fn unique_work(root: &Path) -> Result<PathBuf, Box<dyn Error>> {
    for _ in 0..128 {
        let mut f = std::env::temp_dir();
        f.push(format!(
            "stx-package-consumer-{}-{}",
            std::process::id(),
            randless()
        ));
        match fs::create_dir(&f) {
            Ok(()) => {
                let canonical = f.canonicalize()?;
                require(
                    !canonical.starts_with(root),
                    "Temporary consumer directory must be outside the repository",
                )?;
                return Ok(canonical);
            }
            Err(e) if e.kind() == std::io::ErrorKind::AlreadyExists => continue,
            Err(e) => return Err(e.into()),
        }
    }
    Err("could not create unique temporary consumer directory".into())
}
fn randless() -> String {
    use std::sync::atomic::{AtomicU64, Ordering};
    static N: AtomicU64 = AtomicU64::new(0);
    format!(
        "{}-{}",
        std::process::id(),
        N.fetch_add(1, Ordering::Relaxed)
    )
}
fn xml_escape(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;")
        .replace('\'', "&apos;")
}
fn nuspec(bytes: &[u8], name: &str) -> Result<(String, BTreeMap<String, String>), Box<dyn Error>> {
    let mut reader = Reader::from_reader(bytes);
    reader.config_mut().expand_empty_elements = true;
    let mut stack = Vec::<String>::new();
    let mut fields = BTreeMap::<String, Vec<String>>::new();
    let mut repositories = Vec::new();
    let mut dependencies = 0;
    let mut roots = 0;
    loop {
        match reader.read_event()? {
            Event::Start(element) => {
                let local = std::str::from_utf8(element.local_name().as_ref())?.to_owned();
                if local == "dependency" {
                    dependencies += 1;
                }
                if stack.is_empty() {
                    roots += 1;
                    require(
                        roots == 1 && local == "package",
                        "Expected one package metadata document",
                    )?;
                }
                stack.push(local.clone());
                if stack.len() == 3 && stack[0] == "package" && stack[1] == "metadata" {
                    fields.entry(local.clone()).or_default().push(String::new());
                    if local == "repository" {
                        let mut attributes = BTreeMap::new();
                        for attribute in element.attributes() {
                            let attribute = attribute?;
                            attributes.insert(
                                std::str::from_utf8(attribute.key.as_ref())?.to_owned(),
                                attribute.unescape_value()?.into_owned(),
                            );
                        }
                        repositories.push(attributes);
                    }
                }
            }
            Event::Text(text)
                if stack.len() == 3 && stack[0] == "package" && stack[1] == "metadata" =>
            {
                fields
                    .get_mut(&stack[2])
                    .unwrap()
                    .last_mut()
                    .unwrap()
                    .push_str(&text.unescape()?);
            }
            Event::CData(text)
                if stack.len() == 3 && stack[0] == "package" && stack[1] == "metadata" =>
            {
                fields
                    .get_mut(&stack[2])
                    .unwrap()
                    .last_mut()
                    .unwrap()
                    .push_str(&text.decode()?);
            }
            Event::End(_) => {
                stack.pop();
            }
            Event::DocType(_) => return Err("Package metadata must not contain a DTD".into()),
            Event::Text(text) if stack.is_empty() => {
                require(
                    text.unescape()?.trim().is_empty(),
                    "Text outside package metadata root",
                )?;
            }
            Event::CData(_) if stack.is_empty() => {
                return Err("CDATA outside package metadata root".into());
            }
            Event::Eof => {
                require(
                    roots == 1 && stack.is_empty(),
                    "Incomplete package metadata document",
                )?;
                break;
            }
            _ => {}
        }
    }
    require(
        dependencies == 0,
        format!("Unexpected package dependency: {name}"),
    )?;
    require(
        fields.get("readme") == Some(&vec!["README.md".to_string()]),
        format!("Package readme metadata must name README.md: {name}"),
    )?;
    let expected = if name == GENERATOR {
        "Source generator for System.Text.Xml contracts."
    } else {
        "XML-first serialization with cached and generated contracts."
    };
    require(
        fields.get("description") == Some(&vec![expected.to_string()]),
        format!("Unexpected package description: {name}"),
    )?;
    require(
        repositories.len() == 1
            && repositories[0].get("type").map(String::as_str) == Some("git")
            && repositories[0].get("url").map(String::as_str)
                == Some("https://github.com/ChaseDRedmon/System.Text.Xml"),
        format!("Unexpected package repository metadata: {name}"),
    )?;
    Ok((expected.into(), repositories.remove(0)))
}

fn runtime_policy(runtime: &Value) -> Result<(), Box<dyn Error>> {
    let ro = &runtime["runtimeOptions"];
    require(
        ro["framework"] == json!({"name":"Microsoft.NETCore.App","version":"10.0.8"})
            && ro["rollForward"] == "Disable"
            && ro.get("frameworks").is_none(),
        "Unexpected consumer runtime configuration",
    )
}

fn success_markers(log: &str) -> bool {
    let mut actual: Vec<_> = log
        .split(|c: char| !(c.is_ascii_alphanumeric() || c == '_'))
        .filter(|s| s.starts_with("PACKAGE_"))
        .collect();
    let mut expected: Vec<_> = CONSUMER
        .lines()
        .filter_map(|line| line.trim().strip_prefix("Console.WriteLine(\"PACKAGE_"))
        .map(|tail| &tail[..tail.find([' ', '"']).unwrap_or(tail.len())])
        .map(|s| format!("PACKAGE_{s}"))
        .collect();
    actual.sort_unstable();
    expected.sort_unstable();
    expected.len() == 22
        && expected
            .iter()
            .any(|s| s == "PACKAGE_GENERATED_NAMED_KEY_POLICY_OK")
        && expected
            .iter()
            .any(|s| s == "PACKAGE_SAFE_INDENTED_CONTENT_OK")
        && expected
            .iter()
            .any(|s| s == "PACKAGE_CONTROLLED_FORMATTING_OK")
        && actual == expected
}

fn generated_contexts(generated: &[PathBuf]) -> Result<bool, Box<dyn Error>> {
    if generated.len() != 7 {
        return Ok(false);
    }
    for name in [
        "PackageContext",
        "PackageNamedDefaultContext",
        "PackageNamedMetadataContext",
        "PackageLayoutDefaultContext",
        "PackageLayoutMetadataContext",
        "PackageFormatDefaultContext",
        "PackageFormatMetadataContext",
    ] {
        // Match the generator's SafeHint: uppercase four-digit UTF-16 hex.
        let hint: String = name.encode_utf16().map(|c| format!("{c:04X}")).collect();
        let filename = format!("{hint}.XmlSerializer.g.cs");
        let matches: Vec<_> = generated
            .iter()
            .filter(|p| p.file_name().is_some_and(|f| f == filename.as_str()))
            .collect();
        if matches.len() != 1 {
            return Ok(false);
        }
        let source = text(matches[0])?;
        if !source.contains(&format!("partial class {name} {{"))
            || if name == "PackageContext" {
                !source.contains("RecordInfo")
            } else if name == "PackageLayoutDefaultContext" || name == "PackageLayoutMetadataContext" {
                !source.contains("protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true };")
                    || !source.contains("new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {")
                    || !source.contains("public global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;")
            } else if name == "PackageFormatDefaultContext" || name == "PackageFormatMetadataContext" {
                !source.contains("protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\\t', IndentSize = 1, NewLine = \"\\r\\n\" };")
                    || !source.contains("new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {")
                    || !source.contains("public global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;")
            } else {
                !source.contains("protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { DictionaryKeyPolicy = global::System.Text.Xml.XmlNamingPolicy.SnakeCaseLower };")
            }
        {
            return Ok(false);
        }
    }
    Ok(true)
}

pub fn run(root: &Path, args: &[String]) -> Result<(), Box<dyn Error>> {
    let (pc, cc) = configurations(args)?;
    let out_arg = PathBuf::from(&args[0]);
    let output = if out_arg.is_absolute() {
        out_arg
    } else {
        std::env::current_dir()?.join(out_arg)
    };
    require(!output.exists(), "output directory already exists")?;
    if let Some(parent) = output.parent() {
        fs::create_dir_all(parent)?;
    }
    fs::create_dir(&output)?;
    let output = output.canonicalize()?;
    let work = unique_work(root)?;
    fs::write(
        output.join("work-directory.txt"),
        format!("{}\n", work.display()),
    )?;
    let feed = output.join("feed");
    fs::create_dir(&feed)?;
    let env = vec![
        (
            "NUGET_PACKAGES".into(),
            work.join("packages").display().to_string(),
        ),
        (
            "NUGET_HTTP_CACHE_PATH".into(),
            work.join("http-cache").display().to_string(),
        ),
        ("MSBUILDDISABLENODEREUSE".into(), "1".into()),
        ("DOTNET_CLI_TELEMETRY_OPTOUT".into(), "1".into()),
        (
            "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE".into(),
            "true".into(),
        ),
    ];
    let mut commands = Vec::new();
    let mut packages = Vec::new();
    for name in [RUNTIME, GENERATOR] {
        let dll = if name == GENERATOR {
            format!("analyzers/dotnet/cs/{name}.dll")
        } else {
            format!("lib/net10.0/{name}.dll")
        };
        let built = root
            .join("src")
            .join(name)
            .join("bin")
            .join(&pc)
            .join("net10.0")
            .join(format!("{name}.dll"));
        let mut a = vec![
            "pack".into(),
            root.join("src")
                .join(name)
                .join(format!("{name}.csproj"))
                .display()
                .to_string(),
            "-c".into(),
            pc.clone(),
            "--no-build".into(),
            "--no-restore".into(),
            "-o".into(),
            feed.display().to_string(),
            format!("-p:PackageVersion={VERSION}"),
        ];
        command(
            root,
            &output,
            &mut commands,
            &format!("pack-{name}"),
            a.drain(..).collect(),
            None,
            &env,
            180,
        )?;
        let nupkg = feed.join(format!("{name}.{VERSION}.nupkg"));
        let package_bytes = fs::read(&nupkg)?;
        let mut zip = ZipArchive::new(std::io::Cursor::new(&package_bytes))?;
        crate::zip_guard::unique(&package_bytes, &mut zip)?;
        let names = (0..zip.len())
            .map(|i| Ok(zip.by_index(i)?.name()?.into_owned()))
            .collect::<Result<Vec<_>, zip::result::ZipError>>()?;
        require(
            names
                .iter()
                .filter(|n| n.ends_with(".dll"))
                .cloned()
                .collect::<Vec<_>>()
                == vec![dll.clone()],
            format!("Unexpected DLL payload: {names:?}"),
        )?;
        let mut ns = Vec::new();
        zip.by_name(&format!("{name}.nuspec"))?
            .read_to_end(&mut ns)?;
        let (description, repository) = nuspec(&ns, name)?;
        require(
            names.iter().filter(|n| n.as_str() == "README.md").count() == 1,
            format!("Package must contain exactly one root README.md: {name}"),
        )?;
        let mut readme = Vec::new();
        zip.by_name("README.md")?.read_to_end(&mut readme)?;
        require(
            readme == fs::read(root.join("README.md"))?,
            format!("Package readme differs from repository README.md: {name}"),
        )?;
        if name == GENERATOR {
            require(
                !names.iter().any(|n| {
                    [
                        "lib/",
                        "ref/",
                        "build/",
                        "buildTransitive/",
                        "contentFiles/",
                    ]
                    .iter()
                    .any(|p| n.starts_with(p))
                }),
                "Generator must have analyzer assets only",
            )?;
        }
        let mut payload = Vec::new();
        zip.by_name(&dll)?.read_to_end(&mut payload)?;
        require(
            payload == fs::read(&built)?,
            "Package payload differs from built DLL",
        )?;
        packages.push(json!({"id":name,"version":VERSION,"sha256":sha(&fs::read(nupkg)?),"files":names,"dll":dll,"readme_sha256":sha(&readme),"repository":repository,"description":description}));
    }
    let config_path = work.join("NuGet.Config");
    fs::write(
        &config_path,
        format!(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><packageSources><clear/><add key=\"local\" value=\"{}\"/></packageSources><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>",
            xml_escape(&feed.display().to_string())
        ),
    )?;
    let props = [
        "-p:NuGetAudit=false",
        "-p:UseSharedCompilation=false",
        "-p:DisableImplicitLibraryPacksFolder=true",
        "-p:DisableImplicitNuGetFallbackFolder=true",
        "-p:ImportDirectoryBuildProps=false",
        "-p:ImportDirectoryBuildTargets=false",
    ];
    for (name, source, analyzer, diag) in [
        ("consumer", CONSUMER, true, None),
        ("missing-analyzer", CONSUMER, false, Some("CS0534")),
        ("invalid-setting", INVALID, true, Some("STXG005")),
    ] {
        let dir = work.join(name);
        fs::create_dir(&dir)?;
        fs::write(dir.join("Program.cs"), source)?;
        let mut project = String::from(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>",
        );
        for (k, v) in [
            ("OutputType", "Exe"),
            ("TargetFramework", "net10.0"),
            ("Nullable", "enable"),
            ("ImplicitUsings", "enable"),
            ("LangVersion", "14"),
            ("TreatWarningsAsErrors", "true"),
            ("RuntimeFrameworkVersion", "10.0.8"),
            ("RollForward", "Disable"),
            ("EmitCompilerGeneratedFiles", "true"),
            ("CompilerGeneratedFilesOutputPath", "obj/generated"),
        ] {
            project.push_str(&format!("<{k}>{}</{k}>", xml_escape(v)));
        }
        project.push_str("</PropertyGroup><ItemGroup>");
        for (id, extra) in [(RUNTIME, ""), (GENERATOR, " PrivateAssets=\"all\"")] {
            if id == RUNTIME || analyzer {
                project.push_str(&format!(
                    "<PackageReference Include=\"{id}\" Version=\"{VERSION}\"{extra}/>"
                ));
            }
        }
        project.push_str("</ItemGroup></Project>");
        fs::write(dir.join("Consumer.csproj"), project)?;
        let proj = dir.join("Consumer.csproj");
        let mut restore = vec![
            "restore".into(),
            proj.display().to_string(),
            "--configfile".into(),
            config_path.display().to_string(),
        ];
        restore.extend(props.iter().map(|x| x.to_string()));
        command(
            root,
            &output,
            &mut commands,
            &format!("{name}-restore"),
            restore,
            None,
            &env,
            180,
        )?;
        let assets: Value =
            serde_json::from_slice(&fs::read(dir.join("obj/project.assets.json"))?)?;
        let expected = if analyzer {
            vec![
                format!("{RUNTIME}/{VERSION}"),
                format!("{GENERATOR}/{VERSION}"),
            ]
        } else {
            vec![format!("{RUNTIME}/{VERSION}")]
        };
        let mut actual = assets["libraries"]
            .as_object()
            .ok_or("invalid assets libraries")?
            .keys()
            .cloned()
            .collect::<Vec<_>>();
        actual.sort();
        let mut want = expected;
        want.sort();
        require(actual == want, "Unexpected restored dependency closure")?;
        let sources = assets["project"]["restore"]["sources"]
            .as_object()
            .ok_or("invalid restore sources")?;
        require(
            sources.len() == 1 && sources.contains_key(feed.to_str().ok_or("invalid feed path")?),
            "Nonlocal package source",
        )?;
        let frameworks = assets["project"]["restore"]["frameworks"]
            .as_object()
            .ok_or("invalid restore frameworks")?;
        require(
            frameworks.values().all(|f| {
                f.get("projectReferences")
                    .is_none_or(|v| v.is_null() || v.as_object().is_some_and(|o| o.is_empty()))
            }),
            "Consumer must not resolve project references",
        )?;
        let mut build = vec![
            "build".into(),
            proj.display().to_string(),
            "-c".into(),
            cc.clone(),
            "--no-restore".into(),
        ];
        build.extend(props.iter().map(|x| x.to_string()));
        command(
            root,
            &output,
            &mut commands,
            &format!("{name}-build"),
            build,
            diag,
            &env,
            180,
        )?;
        let binary = dir.join("bin").join(&cc).join("net10.0");
        if diag.is_some() {
            require(
                !binary.join("Consumer.dll").exists(),
                format!("Rejected consumer produced a DLL: {name}"),
            )?;
        } else {
            let runtime: Value =
                serde_json::from_slice(&fs::read(binary.join("Consumer.runtimeconfig.json"))?)?;
            runtime_policy(&runtime)?;
            let generated = walk(&dir.join("obj/generated"), ".XmlSerializer.g.cs")?;
            require(
                generated_contexts(&generated)?,
                "Generated context filenames, identities or policies differ",
            )?;
            require(
                !binary.join(format!("{GENERATOR}.dll")).exists(),
                "Analyzer leaked to runtime output",
            )?;
            let log = command(
                root,
                &output,
                &mut commands,
                "consumer-run",
                vec![binary.join("Consumer.dll").display().to_string()],
                None,
                &env,
                180,
            )?;
            require(success_markers(&log), "Consumer success markers differ")?;
        }
    }
    save(
        &output.join("result.json"),
        &json!({"packages":packages,"commands":commands,"work_directory":work.display().to_string(),"package_configuration":pc,"consumer_configuration":cc,"consumer":"passed","negative_controls":["CS0534","STXG005"],"scope":"Local SDK10.0.300/net10.0 package consumption only; no publication, host matrix, trim or AOT acceptance"}),
    )?;
    println!(
        "Package verification passed; retained evidence: {}; external consumer/cache: {}",
        output.display(),
        work.display()
    );
    Ok(())
}
fn text(p: &Path) -> Result<String, Box<dyn Error>> {
    Ok(fs::read_to_string(p)?)
}
fn walk(p: &Path, suffix: &str) -> Result<Vec<PathBuf>, Box<dyn Error>> {
    let mut out = Vec::new();
    if !p.exists() {
        return Ok(out);
    }
    for e in fs::read_dir(p)? {
        let e = e?;
        let q = e.path();
        if q.is_dir() {
            out.extend(walk(&q, suffix)?)
        } else if q.to_string_lossy().ends_with(suffix) {
            out.push(q)
        }
    }
    Ok(out)
}
fn command(
    root: &Path,
    out: &Path,
    commands: &mut Vec<Value>,
    name: &str,
    args: Vec<String>,
    diagnostic: Option<&str>,
    env: &[(String, String)],
    timeout_secs: u64,
) -> Result<String, Box<dyn Error>> {
    let argv = std::iter::once("dotnet".to_string())
        .chain(args.iter().cloned())
        .collect::<Vec<_>>();
    let mut entry = json!({"name":name,"arguments":args,"command":argv,"cwd":root.display().to_string(),"timeout_seconds":timeout_secs,"expected_diagnostic":diagnostic,"exit_code":null,"timed_out":false,"duration_seconds":null});
    commands.push(entry.clone());
    save(&out.join("commands.json"), &json!(commands))?;
    let captured = crate::process::capture_with_env(root, out, name, &argv, timeout_secs, env);
    let terminal: Value =
        serde_json::from_slice(&fs::read(out.join(format!("{name}-exit.json")))?)?;
    entry.as_object_mut().unwrap().extend(
        terminal
            .as_object()
            .ok_or("Invalid capture terminal")?
            .clone(),
    );
    *commands.last_mut().unwrap() = entry;
    save(&out.join("commands.json"), &json!(commands))?;
    let receipt = captured?;
    let stdout = fs::read(&receipt.stdout)?;
    let stderr = fs::read(&receipt.stderr)?;
    if receipt.timed_out {
        let partial =
            String::from_utf8_lossy(&stdout).into_owned() + &String::from_utf8_lossy(&stderr);
        fs::write(out.join(format!("{name}.log")), partial)?;
        return Err(format!(
            "{name} timed out; retained partial output in {}",
            out.display()
        )
        .into());
    }
    let rendered = String::from_utf8(stdout)? + &String::from_utf8(stderr)?;
    fs::write(out.join(format!("{name}.log")), rendered.as_bytes())?;
    require(
        !receipt.timed_out
            && if let Some(code) = diagnostic {
                receipt.exit_code.is_some_and(|c| c != 0)
                    && rendered.contains(&format!("error {code}:"))
            } else {
                receipt.exit_code == Some(0)
            },
        format!(
            "{name} failed acceptance; see {}",
            out.join(format!("{name}.log")).display()
        ),
    )?;
    Ok(rendered)
}

#[test]
fn generated_fixture_census_rejects_missing_duplicate_unexpected_and_wrong_content() {
    let root = crate::tests::dir("generated-fixture-census");
    let mut paths = Vec::new();
    let mut sources = Vec::new();
    for name in [
        "PackageContext",
        "PackageNamedDefaultContext",
        "PackageNamedMetadataContext",
        "PackageLayoutDefaultContext",
        "PackageLayoutMetadataContext",
        "PackageFormatDefaultContext",
        "PackageFormatMetadataContext",
    ] {
        let hex: String = name.bytes().map(|b| format!("{b:04X}")).collect();
        let path = root.join(format!("{hex}.XmlSerializer.g.cs"));
        let body = if name == "PackageContext" {
            "RecordInfo"
        } else if name == "PackageLayoutDefaultContext" || name == "PackageLayoutMetadataContext" {
            "protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true };\nnew global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;"
        } else if name == "PackageFormatDefaultContext" || name == "PackageFormatMetadataContext" {
            "protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\\t', IndentSize = 1, NewLine = \"\\r\\n\" };\nnew global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::System.Text.Xml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;"
        } else {
            "protected override global::System.Text.Xml.XmlSerializerOptions? CreateGeneratedOptions() => new global::System.Text.Xml.XmlSerializerOptions { DictionaryKeyPolicy = global::System.Text.Xml.XmlNamingPolicy.SnakeCaseLower };"
        };
        let source = format!("partial class {name} {{\n{body}\n}}");
        fs::write(&path, &source).unwrap();
        paths.push(path);
        sources.push(source);
    }
    assert!(generated_contexts(&paths).unwrap());
    let mut reordered = paths.clone();
    reordered.reverse();
    assert!(generated_contexts(&reordered).unwrap());
    let mut extra = paths.clone();
    extra.push(root.join("Unexpected.XmlSerializer.g.cs"));
    assert!(!generated_contexts(&extra).unwrap());
    for i in 0..7 {
        let mut missing = paths.clone();
        missing.remove(i);
        assert!(!generated_contexts(&missing).unwrap());
        let mut duplicate = paths.clone();
        duplicate[i] = paths[(i + 1) % 7].clone();
        assert!(!generated_contexts(&duplicate).unwrap());
        let mut unexpected = paths.clone();
        unexpected[i] = root.join("Unexpected.XmlSerializer.g.cs");
        assert!(!generated_contexts(&unexpected).unwrap());
        let mut bad_sources = vec![
            sources[i].replace("partial class Package", "partial class Wrong"),
            if i == 0 {
                sources[i].replace("RecordInfo", "WrongInfo")
            } else if i < 3 {
                sources[i].replace("SnakeCaseLower", "CamelCase")
            } else {
                sources[i].replace("WriteIndented = true", "WriteIndented = false")
            },
            if i == 0 {
                String::new()
            } else if i < 3 {
                sources[i].replace("DictionaryKeyPolicy =", "OtherPolicy =")
            } else {
                sources[i].replace("WriteIndented =", "OtherSetting =")
            },
        ];
        if i >= 3 {
            bad_sources.extend([
                sources[i].replace(
                    "new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>",
                    "new global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::WrongLayoutRecord>",
                ),
                sources[i].replace("new global::PackageLayoutRecord()", "new global::WrongLayoutRecord()"),
                sources[i].replace(
                    "public global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;",
                    "public global::System.Text.Xml.Serialization.Metadata.XmlTypeInfo<global::WrongLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;",
                ),
            ]);
        }
        if i >= 5 {
            bad_sources.extend([
                sources[i].replace("IndentCharacter = '\\t'", "IndentCharacter = ' '"),
                sources[i].replace("IndentCharacter = '\\t', ", ""),
                sources[i].replace("IndentCharacter =", "OtherCharacter ="),
                sources[i].replace("IndentSize = 1", "IndentSize = 2"),
                sources[i].replace("IndentSize = 1, ", ""),
                sources[i].replace("IndentSize =", "OtherSize ="),
                sources[i].replace("NewLine = \"\\r\\n\"", "NewLine = \"\\n\""),
                sources[i].replace(", NewLine = \"\\r\\n\"", ""),
                sources[i].replace("NewLine =", "OtherNewLine ="),
                sources[i].replace("IndentCharacter = '\\t', IndentSize = 1", "IndentSize = 1, IndentCharacter = '\\t'"),
                sources[i].replace("IndentSize = 1, NewLine = \"\\r\\n\"", "NewLine = \"\\r\\n\", IndentSize = 1"),
            ]);
        }
        for bad in bad_sources {
            assert_ne!(bad, sources[i]);
            fs::write(&paths[i], bad).unwrap();
            assert!(!generated_contexts(&paths).unwrap());
        }
        fs::write(&paths[i], &sources[i]).unwrap();
    }
    assert!(generated_contexts(&paths).unwrap());
}

#[test]
fn named_fixture_marker_is_required_exactly_once_alongside_all_old_markers() {
    let markers: Vec<_> = CONSUMER
        .lines()
        .filter_map(|line| line.trim().strip_prefix("Console.WriteLine(\"PACKAGE_"))
        .map(|tail| {
            format!(
                "PACKAGE_{}",
                &tail[..tail.find([' ', '"']).unwrap_or(tail.len())]
            )
        })
        .collect();
    assert_eq!(markers.len(), 22);
    let named = "PACKAGE_GENERATED_NAMED_KEY_POLICY_OK";
    assert_eq!(markers.iter().filter(|s| s.as_str() == named).count(), 1);
    let layout = "PACKAGE_SAFE_INDENTED_CONTENT_OK";
    assert_eq!(markers.iter().filter(|s| s.as_str() == layout).count(), 1);
    let format = "PACKAGE_CONTROLLED_FORMATTING_OK";
    assert_eq!(markers.iter().filter(|s| s.as_str() == format).count(), 1);
    let valid = markers.join("\n");
    assert!(success_markers(&valid));
    for marker in &markers {
        assert!(!success_markers(&valid.replace(marker, "")));
        assert!(!success_markers(&format!("{valid}\n{marker}")));
    }
    assert!(!success_markers(&format!("{valid}\nPACKAGE_UNEXPECTED_OK")));
    assert!(!success_markers(
        &valid.replace(named, "PACKAGE_WRONG_KEY_POLICY_OK")
    ));
    assert!(!success_markers(
        &valid.replace(layout, "PACKAGE_WRONG_INDENTED_CONTENT_OK")
    ));
    assert!(!success_markers(
        &valid.replace(format, "PACKAGE_WRONG_FORMATTING_OK")
    ));
}
