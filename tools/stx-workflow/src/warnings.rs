//! Once-only local compiler/SARIF gate. No target assemblies are executed.
#[cfg(test)]
mod tests;
use crate::{Result, process};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    fs::{self, OpenOptions},
    io::{Read, Write},
    path::{Component, Path, PathBuf},
};

const USAGE: &str = "verify-warning-consumers NEW_DIR --dotnet-root PATH --illink-analyzer PATH --core PATH --generator PATH --jq PATH [--timeout-seconds 180]";
const COMPILER_VERSION: &str = "5.9.0-1.26570.119 (13555f31c663b9fca05fc48a172e8be68c334d5c)";
const ROLES: [&str; 3] = ["current", "positive", "analysis-disabled"];
const CONTROLS: [&str; 5] = ["malformed", "wrong-line", "wrong-id", "missing", "duplicate"];
type Pins = BTreeMap<String, Value>;

fn require(ok: bool, message: impl Into<String>) -> Result<()> {
    if ok { Ok(()) } else { Err(message.into().into()) }
}

// Reject rather than attempt to escape csc response-file syntax. Spaces/Unicode are supported.
fn path_text(path: &Path) -> Result<&str> {
    let text = path.to_str().ok_or("Non-UTF8 warning-gate path")?;
    require(path.is_absolute(), format!("Absolute path required: {text}"))?;
    require(!text.chars().any(|c| c.is_control() || "\"\\@,;".contains(c)),
        format!("Unsafe response-file path: {text}"))?;
    require(!path.components().any(|c| matches!(c, Component::ParentDir | Component::CurDir)),
        "Dot path components are not supported")?;
    Ok(text)
}

fn input_path(text: &str) -> Result<PathBuf> {
    let path = PathBuf::from(text);
    path_text(&path)?;
    let path = path.canonicalize()?;
    path_text(&path)?;
    Ok(path)
}

fn file(path: &Path) -> Result<()> {
    require(fs::symlink_metadata(path)?.is_file(), format!("Regular file required: {}", path.display()))?;
    require(fs::metadata(path)?.len() > 0, format!("Empty input: {}", path.display()))
}

#[cfg(unix)]
fn executable(path: &Path) -> Result<()> {
    use std::os::unix::fs::PermissionsExt;
    file(path)?;
    require(fs::metadata(path)?.permissions().mode() & 0o111 != 0,
        format!("Executable required: {}", path.display()))
}

#[cfg(not(unix))]
fn executable(_: &Path) -> Result<()> { Err("Warning-consumer verification requires Unix".into()) }

struct Options {
    output: PathBuf,
    dotnet: PathBuf,
    linker: PathBuf,
    core: PathBuf,
    generator: PathBuf,
    jq: PathBuf,
    timeout: u64,
}

impl Options {
    fn parse(args: &[String]) -> Result<Self> {
        let output = args.first().filter(|a| !a.starts_with('-')).ok_or(USAGE)?;
        let mut flags = BTreeMap::new();
        let mut tail = args[1..].chunks_exact(2);
        for pair in &mut tail {
            require(matches!(pair[0].as_str(), "--dotnet-root" | "--illink-analyzer" | "--core" | "--generator" | "--jq" | "--timeout-seconds"),
                format!("Unknown flag: {}", pair[0]))?;
            require(!pair[1].starts_with("--"), format!("Missing value for {}", pair[0]))?;
            require(flags.insert(pair[0].as_str(), pair[1].as_str()).is_none(),
                format!("Duplicate flag: {}", pair[0]))?;
        }
        require(tail.remainder().is_empty(), USAGE)?;
        let get = |name: &str| -> Result<PathBuf> { input_path(flags.get(name).ok_or_else(|| format!("Missing {name}; {USAGE}"))?) };
        let timeout = flags.get("--timeout-seconds").copied().unwrap_or("180");
        require(!timeout.is_empty() && timeout.bytes().all(|c| c.is_ascii_digit()), "Timeout must be a positive finite integer in seconds")?;
        let timeout: u64 = timeout.parse()?;
        require(timeout > 0, "Timeout must be positive")?;
        let output = PathBuf::from(output);
        let output = if output.is_absolute() { output } else { std::env::current_dir()?.join(output) };
        path_text(&output)?;
        // Resolve the existing parent, never an existing final entry (including dangling symlinks).
        let parent = output.parent().ok_or("Output has no parent")?.canonicalize()?;
        let output = parent.join(output.file_name().ok_or("Output has no filename")?);
        path_text(&output)?;
        match fs::symlink_metadata(&output) {
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => (),
            _ => return Err("NEW_DIR must not exist; inspect old evidence, never replay".into()),
        }
        Ok(Self { output, dotnet: get("--dotnet-root")?, linker: get("--illink-analyzer")?,
            core: get("--core")?, generator: get("--generator")?, jq: get("--jq")?, timeout })
    }
}

fn pin(path: &Path) -> Result<Value> {
    let meta = fs::symlink_metadata(path)?;
    require(meta.is_file() || meta.is_dir(), format!("Symlink/special entry outside profile: {}", path.display()))?;
    #[cfg(unix)]
    let mode = {
        use std::os::unix::fs::PermissionsExt;
        Some(meta.permissions().mode() & 0o7777)
    };
    #[cfg(not(unix))]
    let mode: Option<u32> = None;
    if meta.is_dir() { return Ok(json!({"kind":"directory","mode":mode})); }
    let mut input = fs::File::open(path)?;
    let mut hash = Sha256::new();
    let mut buffer = [0u8; 65536];
    let mut bytes = 0u64;
    loop {
        let n = input.read(&mut buffer)?;
        if n == 0 { break; }
        hash.update(&buffer[..n]);
        bytes += n as u64;
    }
    require(bytes == meta.len(), "Input size changed while pinning")?;
    Ok(json!({"kind":"file","bytes":bytes,"mode":mode,"sha256":format!("{:x}",hash.finalize())}))
}

fn collect(path: &Path, pins: &mut Pins) -> Result<()> {
    path_text(path)?;
    let value = pin(path)?;
    let directory = value["kind"] == "directory";
    pins.insert(path_text(path)?.to_owned(), value);
    if directory {
        let mut entries = fs::read_dir(path)?.collect::<std::io::Result<Vec<_>>>()?;
        entries.sort_by_key(|e| e.file_name());
        for entry in entries { collect(&entry.path(), pins)?; }
    }
    Ok(())
}

fn snapshot(roots: &[PathBuf]) -> Result<Pins> {
    let mut pins = Pins::new();
    for path in roots { collect(path, &mut pins)?; }
    Ok(pins)
}

fn write_new(path: &Path, bytes: &[u8]) -> Result<()> {
    OpenOptions::new().write(true).create_new(true).open(path)?.write_all(bytes)?;
    Ok(())
}

fn private_dir(path: &Path) -> Result<()> {
    #[cfg(unix)]
    {
        use std::os::unix::fs::DirBuilderExt;
        fs::DirBuilder::new().mode(0o700).create(path)?;
    }
    #[cfg(not(unix))]
    return Err("Warning-consumer verification requires Unix".into());
    Ok(())
}

fn uri(path: &Path) -> Result<String> {
    let mut uri = String::from("file://");
    for b in path_text(path)?.bytes() {
        if b.is_ascii_alphanumeric() || b"/:-._~!$&'()*+=".contains(&b) { uri.push(b as char); }
        else { uri.push_str(&format!("%{b:02X}")); }
    }
    Ok(uri)
}

struct Gate<'a> {
    root: &'a Path,
    options: &'a Options,
    environment: BTreeMap<String, String>,
    stages: BTreeMap<String, Value>,
}

impl Gate<'_> {
    fn capture(&mut self, label: &str, argv: Vec<String>, expected: Option<i32>, kind: &str) -> Result<process::Receipt> {
        self.stages.insert(label.into(), json!({"status":"RUNNING","kind":kind}));
        let mut wrapped = vec!["/usr/bin/env".into(), "-i".into()];
        wrapped.extend(self.environment.iter().map(|(k,v)| format!("{k}={v}")));
        wrapped.extend(argv);
        let result = process::capture(self.root, &self.options.output.join("captures"), label, &wrapped, self.options.timeout);
        // Keep actual terminal data even when capture failed to spawn or drain streams.
        let terminal = self.options.output.join("captures").join(format!("{label}-exit.json"));
        let receipt = fs::read(&terminal).ok().and_then(|b| serde_json::from_slice::<Value>(&b).ok());
        self.stages.insert(label.into(), json!({"status":"FAILED","kind":kind,"terminal":receipt,"expected_exit":expected,"expected_nonzero":expected.is_none()}));
        let result = result?;
        let accepted = !result.timed_out && match expected {
            Some(code) => result.exit_code == Some(code),
            None => result.exit_code.is_some_and(|c| c != 0),
        };
        require(accepted, format!("{label}: unexpected exit/timeout; inspect retained capture"))?;
        self.stages.get_mut(label).unwrap()["status"] = json!("EXIT_ACCEPTED");
        Ok(result)
    }

    fn compiler(&self) -> Vec<String> {
        vec![self.options.dotnet.join("dotnet").display().to_string(), "exec".into(),
            "--fx-version".into(), "10.0.16".into(), "--roll-forward".into(), "Disable".into(),
            self.options.dotnet.join("sdk/10.0.405/Roslyn/bincore/csc.dll").display().to_string(), "-noconfig".into()]
    }

    fn checker(&mut self, label: &str, role: &str, source: &Path, sarif: &Path, reject: bool) -> Result<()> {
        let fixture = self.root.join("tests/System.Text.Xml.WarningConsumers");
        let args = vec![self.options.jq.display().to_string(), "-e".into(), "--slurpfile".into(),
            "expected".into(), fixture.join("expected.json").display().to_string(), "--arg".into(),
            "role".into(), role.into(), "--arg".into(), "uri".into(), uri(source)?, "-f".into(),
            fixture.join("check-consumer.jq").display().to_string(), sarif.display().to_string()];
        self.capture(label, args, if reject { None } else { Some(0) }, "jq-checker")?;
        self.stages.get_mut(label).unwrap()["status"] = json!(if reject { "EXPECTED_REJECTION_PASS" } else { "EXACT_DIAGNOSTICS_PASS" });
        Ok(())
    }
}

fn profile(o: &Options, root: &Path) -> Result<Vec<PathBuf>> {
    require(cfg!(unix), "Warning-consumer verification requires Unix")?;
    executable(&o.dotnet.join("dotnet"))?;
    executable(&o.jq)?;
    executable(Path::new("/usr/bin/env"))?;
    for (path, name) in [(&o.core, "System.Text.Xml.dll"), (&o.generator, "System.Text.Xml.SourceGeneration.dll"), (&o.linker, "ILLink.RoslynAnalyzer.dll")] {
        file(path)?;
        require(path.file_name().is_some_and(|n| n == name), format!("Expected selected {name}"))?;
    }
    require(o.linker.ends_with("10.0.16/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll"), "ILLink 10.0.16 analyzer path required")?;
    for path in [&o.core, &o.generator] { file(&path.with_extension("pdb"))?; }
    let sdk = o.dotnet.join("sdk/10.0.405");
    require(fs::read_to_string(sdk.join(".version"))?.lines().nth(1) == Some("10.0.405"), "Wrong SDK profile")?;
    let runtime = o.dotnet.join("shared/Microsoft.NETCore.App/10.0.16");
    require(fs::read_to_string(runtime.join(".version"))?.lines().any(|s| s == "10.0.16"), "Wrong runtime profile")?;
    let config: Value = serde_json::from_slice(&fs::read(sdk.join("Roslyn/bincore/csc.runtimeconfig.json"))?)?;
    require(config["runtimeOptions"]["tfm"] == "net10.0"
        && config["runtimeOptions"]["framework"]["name"] == "Microsoft.NETCore.App"
        && config["runtimeOptions"]["framework"]["version"] == "10.0.16", "Wrong compiler runtime profile")?;
    for path in [sdk.join("Roslyn/bincore/csc.dll"), sdk.join("Roslyn/bincore/Microsoft.CodeAnalysis.dll"),
        sdk.join("Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll"), runtime.join("libcoreclr.so"),
        runtime.join("libhostpolicy.so"), o.dotnet.join("host/fxr/10.0.16/libhostfxr.so"),
        o.dotnet.join("packs/Microsoft.NETCore.App.Ref/10.0.16/data/FrameworkList.xml")] { file(&path)?; }
    let refs = o.dotnet.join("packs/Microsoft.NETCore.App.Ref/10.0.16/ref/net10.0");
    let mut refs = fs::read_dir(refs)?.map(|e| e.map(|e| e.path())).collect::<std::io::Result<Vec<_>>>()?
        .into_iter().filter(|p| p.extension().is_some_and(|e| e == "dll")).collect::<Vec<_>>();
    refs.sort();
    require(refs.len() == 167, "Expected exactly 167 reference DLLs in 10.0.16/net10.0")?;
    for path in &refs { file(path)?; path_text(path)?; }
    for name in ["NegativeConsumer.cs", "PositiveConsumer.cs", "consumer.globalconfig", "expected.json", "check-consumer.jq", "route-policy.json", "README.md"] {
        file(&root.join("tests/System.Text.Xml.WarningConsumers").join(name))?;
    }
    Ok(refs)
}

fn environment(o: &Options) -> BTreeMap<String, String> {
    let mut env = BTreeMap::new();
    for (k,v) in [("PATH", "/usr/bin:/bin"), ("LANG", "C.UTF-8"), ("LC_ALL", "C.UTF-8"),
        ("DOTNET_MULTILEVEL_LOOKUP", "0"), ("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
        ("DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE", "true"), ("DOTNET_ADD_GLOBAL_TOOLS_TO_PATH", "false"),
        ("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1"), ("DOTNET_GENERATE_ASPNET_CERTIFICATE", "false"), ("DOTNET_NOLOGO", "1")] {
        env.insert(k.into(), v.into());
    }
    for (k,p) in [("HOME", o.output.join("home")), ("DOTNET_CLI_HOME", o.output.join("cli-home")),
        ("TMPDIR", o.output.join("tmp")), ("TMP", o.output.join("tmp")), ("TEMP", o.output.join("tmp")),
        ("DOTNET_ROOT", o.dotnet.clone())] { env.insert(k.into(), p.display().to_string()); }
    env
}

fn prepare(o: &Options, root: &Path, refs: &[PathBuf], roots: &mut Vec<PathBuf>) -> Result<()> {
    let fixture = root.join("tests/System.Text.Xml.WarningConsumers");
    for role in ROLES {
        let dir = o.output.join(role);
        private_dir(&dir)?;
        private_dir(&dir.join("generated"))?;
        let source = fixture.join(if role == "positive" { "PositiveConsumer.cs" } else { "NegativeConsumer.cs" });
        let mut lines: Vec<String> = ["-nologo", "-target:library", "-langversion:14", "-nullable:enable", "-warnaserror", "-nostdlib+", "-optimize+", "-debug:portable"].iter().map(|s| s.to_string()).collect();
        for (flag, path, suffix) in [("-out:", dir.join("Consumer.dll"), ""),
            ("-errorlog:", dir.join("diagnostics.sarif"), ",version=2.1"),
            ("-generatedfilesout:", dir.join("generated"), ""),
            ("-analyzerconfig:", fixture.join("consumer.globalconfig"), "")] {
            lines.push(format!("{flag}\"{}\"{suffix}", path_text(&path)?));
        }
        if role != "analysis-disabled" { lines.push(format!("-analyzer:\"{}\"", path_text(&o.linker)?)); }
        if role == "positive" { lines.push(format!("-analyzer:\"{}\"", path_text(&o.generator)?)); }
        for path in refs.iter().chain(std::iter::once(&o.core)) { lines.push(format!("-r:\"{}\"", path_text(path)?)); }
        lines.push(format!("\"{}\"", path_text(&source)?));
        let rsp = dir.join("compile.rsp");
        write_new(&rsp, (lines.join("\n") + "\n").as_bytes())?;
        process::save(&dir.join("expectation.json"), &json!({"role":role,"source":source,"independently_expected_source_URI":uri(&source)?,
            "compiler_exit":if role == "current" {1} else {0},"output_DLL":role != "current",
            "diagnostic_counts":{"IL2026":if role == "current" {52} else {0},"IL3050":if role == "current" {52} else {0}},
            "oracle":"additively migrated expected.json + unchanged check-consumer.jq; counts are descriptive, not acceptance","target_execution":false}))?;
        roots.push(rsp);
        roots.push(dir.join("expectation.json"));
    }
    Ok(())
}

fn compile_cases(gate: &mut Gate<'_>, roots: &mut Vec<PathBuf>, before: &mut Pins) -> Result<()> {
    let fixture = gate.root.join("tests/System.Text.Xml.WarningConsumers");
    for role in ROLES {
        let dir = gate.options.output.join(role);
        let label = format!("compile-{role}");
        let mut argv = gate.compiler();
        argv.push(format!("@{}", dir.join("compile.rsp").display()));
        let result = gate.capture(&label, argv, Some(if role == "current" {1} else {0}), "compiler-compile");
        // Preserve ALL outputs (including failed/partial PE/PDB/SARIF/generated source) before inspection.
        let mut outputs = Pins::new();
        collect(&dir, &mut outputs)?;
        let manifest = dir.join("outputs-before-inspection.json");
        process::save(&manifest, &json!(outputs))?;
        // Track outputs as immutable inputs before jq/inspection. Do not repin an old response
        // or expectation to approve changed bytes. Track case roots too, so late files cannot escape.
        for (path, value) in &outputs {
            if let Some(old) = before.get(path) {
                require(old == value, format!("Compile input changed: {path}"))?;
            } else {
                before.insert(path.clone(), value.clone());
                roots.push(PathBuf::from(path));
            }
        }
        before.insert(path_text(&manifest)?.into(), pin(&manifest)?);
        roots.push(manifest);
        result?;
        require(dir.join("Consumer.dll").try_exists()? == (role != "current"), format!("{role}: unexpected DLL state"))?;
        file(&dir.join("diagnostics.sarif"))?;
        if role != "current" { file(&dir.join("Consumer.dll"))?; file(&dir.join("Consumer.pdb"))?; }
        if role == "positive" {
            // The fixture references GeneratedContext.Default and has no handwritten implementation.
            // Fresh generated bytes + successful compile witness the selected analyzer's participation.
            let generated = outputs.iter().filter(|(p,v)| p.ends_with(".cs") && v["kind"] == "file").collect::<Vec<_>>();
            require(!generated.is_empty(), "Selected generator produced no positive source")?;
            let mut context = false;
            for (path, _) in generated {
                let text = fs::read_to_string(path)?;
                context |= text.contains("partial class GeneratedContext") && text.contains("GeneratedModel");
            }
            require(context, "Positive source does not contain the generated fixture context/model")?;
        }
        let source = fixture.join(if role == "positive" { "PositiveConsumer.cs" } else { "NegativeConsumer.cs" });
        gate.checker(&format!("check-{role}"), role, &source, &dir.join("diagnostics.sarif"), false)?;
        gate.stages.get_mut(&label).unwrap()["status"] = json!(if role == "current" { "INTENDED_NEGATIVE_PASS" } else { "ZERO_EXIT_COMPILE_PASS" });
    }
    Ok(())
}

fn controls(gate: &mut Gate<'_>, roots: &mut Vec<PathBuf>, before: &mut Pins) -> Result<()> {
    let original: Value = serde_json::from_slice(&fs::read(gate.options.output.join("current/diagnostics.sarif"))?)?;
    let results = original["runs"][0]["results"].as_array().ok_or("Missing current SARIF results")?;
    require(!results.is_empty(), "Cannot construct tamper controls from empty diagnostics")?;
    for control in CONTROLS {
        let mut value = original.clone();
        match control {
            "malformed" => value = json!({"runs":"bad"}),
            "wrong-line" => {
                let line = value["runs"][0]["results"][0]["locations"][0]["physicalLocation"]["region"]["startLine"].as_u64().ok_or("Missing diagnostic line")?;
                value["runs"][0]["results"][0]["locations"][0]["physicalLocation"]["region"]["startLine"] = json!(line.checked_add(1).ok_or("Line overflow")?);
            }
            "wrong-id" => value["runs"][0]["results"][0]["ruleId"] = json!("WRONG000"),
            "missing" => { value["runs"][0]["results"].as_array_mut().unwrap().pop(); }
            "duplicate" => { value["runs"][0]["results"].as_array_mut().unwrap().push(results[0].clone()); }
            _ => unreachable!(),
        }
        let path = gate.options.output.join(format!("tamper-{control}.sarif"));
        process::save(&path, &value)?;
        // Pin each new control before jq consumes it; the shared input postcheck includes it.
        let value = pin(&path)?;
        let manifest = gate.options.output.join(format!("tamper-{control}-before.json"));
        process::save(&manifest, &value)?;
        before.insert(path_text(&path)?.into(), value);
        before.insert(path_text(&manifest)?.into(), pin(&manifest)?);
        roots.push(manifest);
        roots.push(path.clone());
        let source = gate.root.join("tests/System.Text.Xml.WarningConsumers/NegativeConsumer.cs");
        gate.checker(&format!("tamper-{control}"), "current", &source, &path, true)?;
    }
    Ok(())
}

pub fn run(root: &Path, args: &[String]) -> Result<()> {
    let o = Options::parse(args)?;
    path_text(root)?;
    let fixture = root.join("tests/System.Text.Xml.WarningConsumers");
    let mut roots = vec![fixture.clone(), o.dotnet.join("dotnet"), o.dotnet.join("sdk/10.0.405/.version"),
        o.dotnet.join("sdk/10.0.405/Roslyn/bincore"), o.dotnet.join("shared/Microsoft.NETCore.App/10.0.16"),
        o.dotnet.join("host/fxr"), o.dotnet.join("packs/Microsoft.NETCore.App.Ref/10.0.16"),
        o.core.parent().ok_or("Core has no parent")?.to_owned(), o.generator.parent().ok_or("Generator has no parent")?.to_owned(),
        o.linker.parent().ok_or("Analyzer has no parent")?.to_owned(), o.jq.clone(), PathBuf::from("/usr/bin/env"),
        std::env::current_exe()?.canonicalize()?];
    for input in &roots {
        require(!o.output.starts_with(input) && !input.starts_with(&o.output), "NEW_DIR must be disjoint from all input trees")?;
    }
    private_dir(&o.output)?;
    let mut gate = Gate { root, options: &o, environment: environment(&o), stages: BTreeMap::new() };
    for label in ["preflight".to_string(), "compiler-version".into()].into_iter()
        .chain(ROLES.into_iter().flat_map(|r| [format!("compile-{r}"), format!("check-{r}")]))
        .chain(CONTROLS.into_iter().map(|c| format!("tamper-{c}"))) {
        gate.stages.insert(label, json!({"status":"UNRUN"}));
    }
    let mut before = None;
    let result = (|| -> Result<()> {
        gate.stages.insert("preflight".into(), json!({"status":"RUNNING"}));
        for name in ["captures", "home", "cli-home", "tmp", "input-images"] { private_dir(&o.output.join(name))?; }
        process::save(&o.output.join("environment.json"), &json!({"launcher":"/usr/bin/env -i","allowlist":gate.environment,
            "env_wrapper_inherits_until_exec":true,"sandbox":false}))?;
        roots.push(o.output.join("environment.json"));
        // Freeze the complete local profile before profile validation or native use.
        let pins = snapshot(&roots)?;
        process::save(&o.output.join("inputs-before.json"), &json!(pins))?;
        before = Some(pins);
        let refs = profile(&o, root)?;
        // Retain selected image/PDB and fixture bytes, without substituting copied inputs in argv.
        for (prefix, paths) in [("core", vec![o.core.clone(), o.core.with_extension("pdb")]),
            ("generator", vec![o.generator.clone(), o.generator.with_extension("pdb")]),
            ("fixture", fs::read_dir(&fixture)?.map(|e| e.map(|e|e.path())).collect::<std::io::Result<Vec<_>>>()?)] {
            for path in paths {
                if path.is_file() {
                    let name = path.file_name().ok_or("Missing image name")?.to_str().ok_or("Non-UTF8 image name")?;
                    write_new(&o.output.join("input-images").join(format!("{prefix}-{name}")), &fs::read(&path)?)?;
                }
            }
        }
        roots.push(o.output.join("input-images"));
        prepare(&o, root, &refs, &mut roots)?;
        // Add exclusively generated response/expectation inputs without replacing any prior pin.
        for path in &roots {
            if !before.as_ref().unwrap().contains_key(path_text(path)?) { collect(path, before.as_mut().unwrap())?; }
        }
        process::save(&o.output.join("inputs-before-native.json"), &json!(before))?;
        gate.stages.get_mut("preflight").unwrap()["status"] = json!("PASS");
        let mut argv = gate.compiler(); argv.push("-version".into());
        let version = gate.capture("compiler-version", argv, Some(0), "compiler-version")?;
        require(fs::read_to_string(&version.stdout)?.trim() == COMPILER_VERSION, "Unexpected compiler version; raw output retained")?;
        gate.stages.get_mut("compiler-version").unwrap()["status"] = json!("PASS");
        compile_cases(&mut gate, &mut roots, before.as_mut().unwrap())?;
        controls(&mut gate, &mut roots, before.as_mut().unwrap())?;
        Ok(())
    })();
    // Always attempt postcheck, including failures; never discard the original failure.
    let postcheck = (|| -> Result<()> {
        let expected = before.as_mut().ok_or("Initial input pinning did not complete")?;
        process::save(&o.output.join("inputs-before-postcheck.json"), &json!(expected))?;
        let after = snapshot(&roots)?;
        process::save(&o.output.join("inputs-after.json"), &json!(after))?;
        require(*expected == after, "Input bytes/modes/tree membership changed during verification")
    })();
    let accepted = result.is_ok() && postcheck.is_ok();
    let failure = result.as_ref().err().map(|e| e.to_string());
    if !accepted {
        for stage in gate.stages.values_mut() {
            if stage["status"] == "RUNNING" || stage["status"] == "EXIT_ACCEPTED" { stage["status"] = json!("FAILED"); }
        }
    }
    let mut outputs = Pins::new();
    let archive = collect(&o.output, &mut outputs);
    // Evidence retention failure must also prevent a green terminal.
    let accepted = accepted && archive.is_ok();
    process::save(&o.output.join("retained-output-pins.json"), &json!({"pins":outputs,"error":archive.err().map(|e|e.to_string())}))?;
    let artifact_files = outputs.values().filter(|v| v["kind"] == "file").count();
    let completed_processes = gate.stages.values().filter(|s| s["terminal"]["exit_code"].is_i64() || s["terminal"]["signal"].is_i64()).count();
    let compiler_attempts = gate.stages.values().filter(|s| s["kind"] == "compiler-compile").count();
    let process_attempts = gate.stages.values().filter(|s| s.get("kind").is_some()).count();
    process::save(&o.output.join("summary.json"), &json!({"status":if accepted {"PASS"} else {"FAIL"}, "failure":failure,
        "input_postcheck":if postcheck.is_ok() {"UNCHANGED"} else {"FAILED"},"input_postcheck_error":postcheck.err().map(|e|e.to_string()),
        "stages":gate.stages,"process_attempts":process_attempts,"completed_native_processes":completed_processes,
        "actual_compile_attempts":compiler_attempts,"retained_artifact_files_before_terminal_reports":artifact_files,
        "compiler_profile":"SDK10.0.405 / csc5.9.0-1.26570.119 / C#14 / runtime10.0.16 Disable / refs10.0.16",
        "target_assembly_execution_processes":0,"serialization_execution_processes":0,"AOT_acceptance":false,
        "sandbox_claim":false,"authenticated_build_provenance":false,"automatic_retry":false,
        "assertion_counts":"not process/artifact counts; exact unchanged jq oracle decides diagnostics",
        "scope":"W1 local offline compile/SARIF only; current is intended exit1/noDLL, positive and disabled are exit0/DLL"}))?;
    require(accepted, format!("Warning-consumer gate failed; inspect {}; dependent stages UNRUN; no replay/retry", o.output.display()))?;
    println!("PASS W1: three compile outcomes, five checker rejections; zero target executions; {}", o.output.display());
    Ok(())
}
