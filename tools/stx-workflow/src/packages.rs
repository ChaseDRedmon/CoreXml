use quick_xml::{Reader, XmlVersion, events::{BytesRef, Event}};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    error::Error,
    fs,
    io::{Read, Write},
    path::{Path, PathBuf},
};
use zip::ZipArchive;

#[cfg(test)]
mod tests;

const VERSION: &str = "0.0.0-local";
const RUNTIME: &str = "CoreXml";
const GENERATOR: &str = "CoreXml.SourceGeneration";
const CONSUMER: &str = include_str!("../fixtures/consumer.cs");
const INVALID: &str = include_str!("../fixtures/invalid.cs");
fn require(ok: bool, message: impl Into<String>) -> Result<(), Box<dyn Error>> {
    if ok {
        Ok(())
    } else {
        Err(message.into().into())
    }
}
fn sha(bytes: &[u8]) -> String {
    crate::hex_lower(&Sha256::digest(bytes))
}
fn preview_version(value: &str) -> bool {
    fn decimal(value: &str) -> bool {
        !value.is_empty()
            && value.bytes().all(|b| b.is_ascii_digit())
            && (value == "0" || !value.starts_with('0'))
    }
    let Some((core, revision)) = value.split_once("-preview.") else {
        return false;
    };
    let parts: Vec<_> = core.split('.').collect();
    parts.len() == 3 && parts.iter().all(|p| decimal(p))
        && decimal(revision) && revision != "0"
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
            flag == "--configuration" || flag == "--consumer-configuration"
                || flag == "--package-version",
            format!("unknown option {flag}"),
        )?;
        let value = args
            .get(i + 1)
            .ok_or_else(|| format!("missing value for {flag}"))?;
        require(
            if flag == "--package-version" {
                preview_version(value)
            } else {
                value == "Release" || value == "Debug"
            },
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
fn is_xml10_char(c: char) -> bool {
    matches!(c, '\u{9}' | '\u{a}' | '\u{d}' | '\u{20}'..='\u{d7ff}' | '\u{e000}'..='\u{fffd}' | '\u{10000}'..='\u{10ffff}')
}

fn resolve_general_ref(reference: &BytesRef<'_>) -> Result<String, Box<dyn Error>> {
    if let Some(ch) = reference.resolve_char_ref()? {
        require(
            is_xml10_char(ch),
            format!("Illegal XML 1.0 character reference: &{};", reference.as_ref()),
        )?;
        return Ok(ch.to_string());
    }
    quick_xml::escape::resolve_predefined_entity(reference.as_ref())
        .map(str::to_owned)
        .ok_or_else(|| format!("Unrecognized XML entity reference: &{};", reference.as_ref()).into())
}

fn project_description(root: &Path, name: &str) -> Result<String, Box<dyn Error>> {
    let csproj_path = root.join("src").join(name).join(format!("{name}.csproj"));
    let bytes = fs::read(&csproj_path)?;
    let mut reader = Reader::from_reader(bytes.as_slice());
    reader.config_mut().expand_empty_elements = true;
    let mut stack = Vec::<String>::new();
    let mut descriptions = Vec::<String>::new();
    let mut roots = 0;
    loop {
        match reader.read_event()? {
            Event::Start(element) => {
                let local = element.local_name().as_ref().to_owned();
                if stack.is_empty() {
                    roots += 1;
                    require(
                        roots == 1 && local == "Project",
                        format!("Expected one <Project> document in src/{name}/{name}.csproj"),
                    )?;
                }
                stack.push(local.clone());
                if stack.len() == 3
                    && stack[0] == "Project"
                    && stack[1] == "PropertyGroup"
                    && local == "Description"
                {
                    descriptions.push(String::new());
                }
            }
            Event::Text(text)
                if stack.len() == 3
                    && stack[0] == "Project"
                    && stack[1] == "PropertyGroup"
                    && stack[2] == "Description" =>
            {
                descriptions
                    .last_mut()
                    .unwrap()
                    .push_str(&text.xml10_content());
            }
            Event::GeneralRef(reference)
                if stack.len() == 3
                    && stack[0] == "Project"
                    && stack[1] == "PropertyGroup"
                    && stack[2] == "Description" =>
            {
                descriptions
                    .last_mut()
                    .unwrap()
                    .push_str(&resolve_general_ref(&reference)?);
            }
            Event::CData(text)
                if stack.len() == 3
                    && stack[0] == "Project"
                    && stack[1] == "PropertyGroup"
                    && stack[2] == "Description" =>
            {
                descriptions
                    .last_mut()
                    .unwrap()
                    .push_str(&text.xml10_content());
            }
            Event::End(_) => {
                stack.pop();
            }
            Event::DocType(_) => {
                return Err(format!("Project file must not contain a DTD: {name}").into());
            }
            Event::Text(text) if stack.is_empty() => {
                require(
                    text.xml10_content().trim().is_empty(),
                    format!("Text outside <Project> root in src/{name}/{name}.csproj"),
                )?;
            }
            Event::GeneralRef(_) if stack.is_empty() => {
                return Err(format!("Entity reference outside <Project> root in src/{name}/{name}.csproj").into());
            }
            Event::GeneralRef(reference) => {
                let _ = resolve_general_ref(&reference)?;
            }
            Event::CData(_) if stack.is_empty() => {
                return Err(format!("CDATA outside <Project> root in src/{name}/{name}.csproj").into());
            }
            Event::Eof => {
                require(
                    roots == 1 && stack.is_empty(),
                    format!("Incomplete project document: src/{name}/{name}.csproj"),
                )?;
                break;
            }
            _ => {}
        }
    }
    require(
        descriptions.len() == 1,
        format!("Expected exactly one <Description> in src/{name}/{name}.csproj"),
    )?;
    let description = descriptions.remove(0).trim().to_owned();
    require(
        description.starts_with("[Core Tier] ") && description.len() > "[Core Tier] ".len(),
        format!("Expected non-empty [Core Tier] <Description> in src/{name}/{name}.csproj"),
    )?;
    Ok(description)
}

fn nuspec(
    bytes: &[u8],
    name: &str,
    version: &str,
    expected_description: &str,
) -> Result<(String, BTreeMap<String, String>), Box<dyn Error>> {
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
                let local = element.local_name().as_ref().to_owned();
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
                            let value = attribute.normalized_value(XmlVersion::Explicit1_0)?.into_owned();
                            require(
                                value.chars().all(is_xml10_char),
                                "Illegal XML 1.0 character in repository attribute",
                            )?;
                            attributes.insert(attribute.key.as_ref().to_owned(), value);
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
                    .push_str(&text.xml10_content());
            }
            Event::GeneralRef(reference)
                if stack.len() == 3 && stack[0] == "package" && stack[1] == "metadata" =>
            {
                fields
                    .get_mut(&stack[2])
                    .unwrap()
                    .last_mut()
                    .unwrap()
                    .push_str(&resolve_general_ref(&reference)?);
            }
            Event::CData(text)
                if stack.len() == 3 && stack[0] == "package" && stack[1] == "metadata" =>
            {
                fields
                    .get_mut(&stack[2])
                    .unwrap()
                    .last_mut()
                    .unwrap()
                    .push_str(&text.xml10_content());
            }
            Event::End(_) => {
                stack.pop();
            }
            Event::DocType(_) => return Err("Package metadata must not contain a DTD".into()),
            Event::Text(text) if stack.is_empty() => {
                require(
                    text.xml10_content().trim().is_empty(),
                    "Text outside package metadata root",
                )?;
            }
            Event::GeneralRef(_) if stack.is_empty() => {
                return Err("Entity reference outside package metadata root".into());
            }
            Event::GeneralRef(reference) => {
                let _ = resolve_general_ref(&reference)?;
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
        fields.get("id") == Some(&vec![name.to_string()])
            && fields.get("version") == Some(&vec![version.to_string()]),
        format!("Package metadata must contain exactly the selected id and version: {name}/{version}"),
    )?;
    require(
        fields.get("readme") == Some(&vec!["README.md".to_string()]),
        format!("Package readme metadata must name README.md: {name}"),
    )?;
    require(
        !expected_description.is_empty()
            && fields.get("description") == Some(&vec![expected_description.to_string()]),
        format!("Unexpected package description: {name}"),
    )?;
    require(
        repositories.len() == 1
            && repositories[0].get("type").map(String::as_str) == Some("git")
            && repositories[0].get("url").map(String::as_str)
                == Some("https://github.com/ChaseDRedmon/CoreXml"),
        format!("Unexpected package repository metadata: {name}"),
    )?;
    Ok((expected_description.into(), repositories.remove(0)))
}

fn runtime_policy(runtime: &Value) -> Result<(), Box<dyn Error>> {
    let ro = &runtime["runtimeOptions"];
    require(
        ro["framework"] == json!({"name":"Microsoft.NETCore.App","version":"10.0.16"})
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
        let has_decl = source.contains(&format!("partial class {name}\n{{"))
            || source.contains(&format!("partial class {name}\r\n{{"))
            || source.contains(&format!("partial class {name} {{"));
        if !has_decl
            || if name == "PackageContext" {
                !source.contains("RecordInfo")
            } else if name == "PackageLayoutDefaultContext" || name == "PackageLayoutMetadataContext" {
                !source.contains("protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true };")
                    || !source.contains("new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {")
                    || !source.contains("public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;")
            } else if name == "PackageFormatDefaultContext" || name == "PackageFormatMetadataContext" {
                !source.contains("protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\\t', IndentSize = 1, NewLine = \"\\r\\n\" };")
                    || !source.contains("new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {")
                    || !source.contains("public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;")
            } else {
                !source.contains("protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { DictionaryKeyPolicy = global::CoreXml.XmlNamingPolicy.SnakeCaseLower };")
            }
        {
            return Ok(false);
        }
    }
    Ok(true)
}

// Package-local byte/membership fences; these assume a stable trusted filesystem.
// Snapshots are read-only; only the evidence ledger performs bounded archival writes.
fn package_snapshot(
    path: &Path,
    inputs_only: bool,
) -> Result<Value, Box<dyn Error>> {
    fn visit(
        path: &Path,
        relative: &Path,
        inputs_only: bool,
        entries: &mut BTreeMap<String, Value>,
    ) -> Result<(), Box<dyn Error>> {
        let metadata = match fs::symlink_metadata(path) {
            Ok(metadata) => metadata,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound && relative.as_os_str().is_empty() => {
                entries.insert(String::new(), json!({"kind":"absent"}));
                return Ok(());
            }
            Err(error) => return Err(error.into()),
        };
        require(!metadata.file_type().is_symlink(), "Symlink in package fence")?;
        #[cfg(unix)]
        let mode = {
            use std::os::unix::fs::PermissionsExt;
            metadata.permissions().mode() & 0o7777
        };
        #[cfg(not(unix))]
        let mode = 0;
        let key = relative.to_str().ok_or("Non-UTF8 package member")?.to_string();
        if metadata.is_dir() {
            entries.insert(key, json!({"kind":"directory","mode":mode}));
            for child in fs::read_dir(path)? {
                let child = child?;
                if inputs_only && relative.as_os_str().is_empty()
                    && (child.file_name() == "bin" || child.file_name() == "obj") {
                    continue;
                }
                visit(&child.path(), &relative.join(child.file_name()), inputs_only, entries)?;
            }
        } else {
            require(metadata.is_file(), "Special file in package fence")?;
            let bytes = fs::read(path)?;
            let hash = sha(&bytes);
            entries.insert(key, json!({"kind":"file","mode":mode,"bytes":bytes.len(),"sha256":hash}));
        }
        Ok(())
    }
    let mut entries = BTreeMap::new();
    visit(path, Path::new(""), inputs_only, &mut entries)?;
    Ok(json!(entries))
}

// Expected evidence lives only in memory: no saved manifest hashes itself.
// ponytail: rehash bounded evidence per owned write; optimize only after measured cost.
// Feed contents are producer outputs until complete-feed is pinned separately.
struct PackageEvidence {
    output: PathBuf,
    members: Value,
}
impl PackageEvidence {
    fn owned_mode(mode: u32) -> u32 {
        #[cfg(unix)]
        { mode }
        #[cfg(not(unix))]
        { let _ = mode; 0 }
    }
    fn file_member(bytes: &[u8], mode: u32) -> Value {
        json!({"kind":"file","mode":mode,"bytes":bytes.len(),"sha256":sha(bytes)})
    }
    fn create_file(path: &Path, bytes: &[u8]) -> Result<(), Box<dyn Error>> {
        let mut options = fs::OpenOptions::new();
        options.write(true).create_new(true);
        #[cfg(unix)]
        {
            use std::os::unix::fs::OpenOptionsExt;
            options.mode(0o600);
        }
        options.open(path)?.write_all(bytes)?;
        Ok(())
    }
    fn new(output: &Path) -> Result<Self, Box<dyn Error>> {
        let initial = package_snapshot(output, false)?;
        require(initial.as_object().is_some_and(|m| m.len() == 1)
            && initial[""]["kind"] == "directory", "Package evidence directory must be empty")?;
        let mut expected = initial.clone();
        for directory in ["retained-by-sha256", "feed"] {
            let mut builder = fs::DirBuilder::new();
            #[cfg(unix)]
            {
                use std::os::unix::fs::DirBuilderExt;
                builder.mode(0o700);
            }
            builder.create(output.join(directory))?;
            expected.as_object_mut().ok_or("Invalid evidence membership")?
                .insert(directory.into(), json!({"kind":"directory","mode":Self::owned_mode(0o700)}));
        }
        require(package_snapshot(output, false)? == expected, "Unexpected initial evidence members")?;
        let mut evidence = Self { output: output.to_path_buf(), members: initial };
        evidence.accept(expected)?;
        Ok(evidence)
    }
    fn snapshot(&self) -> Result<Value, Box<dyn Error>> {
        let mut snapshot = package_snapshot(&self.output, false)?;
        // Only feed descendants are stage-produced; its root and all other names stay fenced.
        snapshot.as_object_mut().ok_or("Invalid evidence membership")?
            .retain(|path, _| !path.starts_with("feed/"));
        Ok(snapshot)
    }
    fn check(&self) -> Result<(), Box<dyn Error>> {
        require(self.snapshot()? == self.members, "Retained package evidence changed")
    }
    fn accept(&mut self, expected: Value) -> Result<(), Box<dyn Error>> {
        require(self.snapshot()? == expected, "Package evidence differs from intended write")?;
        self.members = expected;
        Ok(())
    }
    fn write(&mut self, file: &str, bytes: &[u8]) -> Result<(), Box<dyn Error>> {
        self.check()?;
        require(!file.is_empty() && file != "." && file != ".."
            && !file.contains(['/', '\\']), "Invalid owned evidence path")?;
        let path = self.output.join(file);
        let mut expected = self.members.clone();
        let member = if let Some(previous) = self.members.get(file) {
            require(file == "commands.json" && previous["kind"] == "file",
                "Package evidence already exists")?;
            let mut member = previous.clone();
            member["bytes"] = json!(bytes.len());
            member["sha256"] = json!(sha(bytes));
            // This is the sole authorized rewrite; retain the trusted old kind and mode.
            fs::OpenOptions::new().write(true).truncate(true).open(&path)?.write_all(bytes)?;
            member
        } else {
            Self::create_file(&path, bytes)?;
            Self::file_member(bytes, Self::owned_mode(0o600))
        };
        expected.as_object_mut().ok_or("Invalid evidence membership")?
            .insert(file.to_string(), member);
        require(fs::read(&path)? == bytes, "Owned package evidence bytes differ from intended write")?;
        self.accept(expected)
    }
    fn save(&mut self, file: &str, value: &Value) -> Result<(), Box<dyn Error>> {
        self.write(file, &serde_json::to_vec_pretty(value)?)
    }
    fn retain(&mut self, path: &Path, inputs_only: bool) -> Result<Value, Box<dyn Error>> {
        self.check()?;
        let snapshot = package_snapshot(path, inputs_only)?;
        let mut expected = self.members.clone();
        for (relative, source) in snapshot.as_object().ok_or("Invalid source membership")? {
            if source["kind"] != "file" { continue; }
            let source_path = if relative.is_empty() { path.to_path_buf() } else { path.join(relative) };
            let bytes = fs::read(source_path)?;
            require(source["bytes"] == json!(bytes.len()) && source["sha256"] == json!(sha(&bytes)),
                "Package source changed before retention")?;
            let file = format!("retained-by-sha256/{}", sha(&bytes));
            let member = Self::file_member(&bytes, Self::owned_mode(0o600));
            if let Some(previous) = expected.get(&file) {
                require(*previous == member, "Retained package blob differs from intended bytes/mode")?;
            } else {
                Self::create_file(&self.output.join(&file), &bytes)?;
                expected.as_object_mut().ok_or("Invalid evidence membership")?.insert(file.clone(), member);
            }
            let retained = fs::read(self.output.join(&file))?;
            require(retained == bytes && file == format!("retained-by-sha256/{}", sha(&retained)),
                "Retained package blob readback differs from intended hash/bytes")?;
        }
        require(package_snapshot(path, inputs_only)? == snapshot, "Package source changed during retention")?;
        // Compare every old member and only the intended new content-addressed blobs.
        self.accept(expected)?;
        Ok(snapshot)
    }
    fn before_capture(&self, name: &str) -> Result<(), Box<dyn Error>> {
        self.check()?;
        for suffix in ["attempt.json", "group.json", "exit.json", "stdout.bin", "stderr.bin"] {
            require(!self.output.join(format!("{name}-{suffix}")).try_exists()?,
                "Capture evidence already exists")?;
        }
        Ok(())
    }
    fn after_capture(&mut self, name: &str) -> Result<(), Box<dyn Error>> {
        let actual = self.snapshot()?;
        let mut previous = actual.clone();
        for suffix in ["attempt.json", "group.json", "exit.json", "stdout.bin", "stderr.bin"] {
            if let Some(member) = previous.as_object_mut().ok_or("Invalid capture membership")?
                .remove(&format!("{name}-{suffix}")) {
                require(member["kind"] == "file", "Invalid capture evidence kind")?;
            }
        }
        // Preserve only the current EMPTY log-directory failure artifact. It remains
        // fenced while the terminal is indexed, then the exclusive owned log write fails.
        let log = format!("{name}.log");
        if self.members.get(&log).is_none()
            && previous.get(&log).is_some_and(|member| member["kind"] == "directory")
            && !previous.as_object().ok_or("Invalid capture membership")?.keys()
                .any(|path| path.starts_with(&format!("{log}/"))) {
            previous.as_object_mut().ok_or("Invalid capture membership")?.remove(&log);
        }
        require(previous == self.members, "Package evidence changed during invocation")?;
        // Only the bounded capture delta (or failure artifact) is newly observed here.
        // All owned writes instead advance exclusively from intended in-memory bytes.
        self.members = actual;
        Ok(())
    }
}

fn required_package_input(path: &Path, directory: bool) -> Result<(), Box<dyn Error>> {
    let mut ancestor = PathBuf::new();
    for component in path.components() {
        require(matches!(component, std::path::Component::RootDir | std::path::Component::Normal(_)),
            "Unsupported required package input path")?;
        ancestor.push(component.as_os_str());
        require(!fs::symlink_metadata(&ancestor)?.file_type().is_symlink(),
            "Symlink in required package input path")?;
    }
    let metadata = fs::symlink_metadata(path)?;
    require(if directory { metadata.is_dir() } else { metadata.is_file() },
        format!("Wrong required package input kind: {}", path.display()))?;
    if directory {
        require(fs::read_dir(path)?.next().transpose()?.is_some(),
            format!("Empty required package input: {}", path.display()))?;
    }
    Ok(())
}

fn check_command_index(out: &Path, commands: &[Value]) -> Result<(), Box<dyn Error>> {
    let path = out.join("commands.json");
    if commands.is_empty() && !path.try_exists()? { return Ok(()); }
    required_package_input(&path, false)?;
    require(fs::read(path)? == serde_json::to_vec_pretty(commands)?,
        "Package command index differs from in-memory ordered entries")
}

fn pin_package_path(
    path: &Path,
    inputs_only: bool,
    evidence: &mut PackageEvidence,
    label: &str,
    pins: &mut Vec<(PathBuf, bool, Value)>,
) -> Result<(), Box<dyn Error>> {
    check_package_pins(pins)?;
    require(fs::symlink_metadata(path).is_ok(), "Missing required package pin")?;
    let snapshot = evidence.retain(path, inputs_only)?;
    evidence.save(&format!("{label}-pins.json"),
        &json!({"path":path,"inputs_only":inputs_only,"members":snapshot}))?;
    pins.push((path.to_path_buf(), inputs_only, snapshot));
    Ok(())
}

fn check_package_pins(pins: &[(PathBuf, bool, Value)]) -> Result<(), Box<dyn Error>> {
    for (path, inputs_only, expected) in pins {
        require(package_snapshot(path, *inputs_only)? == *expected,
            format!("Package input/output membership or bytes changed: {}", path.display()))?;
    }
    Ok(())
}

fn negative_dll_absent(dir: &Path, configuration: &str, name: &str) -> Result<(), Box<dyn Error>> {
    for tree in ["bin", "obj"] {
        let members = package_snapshot(&dir.join(tree).join(configuration), false)?;
        require(!members.as_object().ok_or("Invalid package membership")?.keys().any(|p| {
            Path::new(p).file_name().is_some_and(|n| n == "Consumer.dll")
        }), format!("Rejected consumer produced a DLL: {name}"))?;
    }
    Ok(())
}

// Independently specified against the whole pinned fixtures, not compiler output.
fn negative_causes(name: &str) -> Result<Vec<Value>, Box<dyn Error>> {
    let mut causes = Vec::new();
    let contexts: Vec<(&str, usize)> = match name {
        "missing-analyzer-build" => vec![
            ("PackageContext", 631), ("PackageNamedDefaultContext", 641),
            ("PackageNamedMetadataContext", 644), ("PackageLayoutDefaultContext", 662),
            ("PackageLayoutMetadataContext", 665), ("PackageFormatDefaultContext", 669),
            ("PackageFormatMetadataContext", 672),
        ],
        "invalid-setting-build" => {
            causes.push(json!({"id":"CXMLG005","line":5,"column":29,
                "message":"'MaxDepth' must be an integer constant from 1 through 1024."}));
            vec![("BadContext", 7)]
        }
        _ => return Err("Unknown package negative case".into()),
    };
    for (class, line) in contexts {
        causes.push(json!({"id":"CS0534","line":line,"column":22,
            "message":format!("'{class}' does not implement inherited abstract member 'XmlSerializerContext.GetTypeInfo(Type)'")}));
    }
    Ok(causes)
}

fn diagnostic_path(cwd: &Path, printed: &str) -> Result<PathBuf, Box<dyn Error>> {
    use std::path::Component;
    require(!printed.is_empty() && !printed.chars().any(char::is_control)
        && !printed.contains('\\') && !printed.contains("//")
        && !printed.ends_with('/')
        && !printed.split('/').any(|part| part == "." || part == ".."),
        "Unsupported diagnostic path")?;
    let joined = cwd.join(printed);
    require(cwd.is_absolute() && joined.is_absolute(), "Diagnostic cwd must be absolute")?;
    let mut owner = PathBuf::new();
    for component in joined.components() {
        require(matches!(component, Component::RootDir | Component::Normal(_)),
            "Unsupported diagnostic path component")?;
        owner.push(component.as_os_str());
        require(!fs::symlink_metadata(&owner)?.file_type().is_symlink(),
            "Symlink in diagnostic owner path")?;
    }
    Ok(owner)
}

fn negative_records(
    stdout: &str,
    stderr: &str,
    cwd: &Path,
    project: &Path,
    expected: &[Value],
) -> Result<Value, Box<dyn Error>> {
    let source = project.parent().ok_or("Missing negative case directory")?.join("Program.cs");
    let mut originals = BTreeMap::<usize, String>::new();
    let mut summaries = BTreeMap::<usize, String>::new();
    let mut records = Vec::new();
    let mut summary_headers = 0;
    let mut footer = None;
    let mut footer_in_summary = false;
    for (stream, raw) in [("stdout", stdout), ("stderr", stderr)] {
        require(raw.is_empty() || raw.ends_with('\n'), "Incomplete negative diagnostic stream")?;
        let mut summary = false;
        for (index, line) in raw.split_terminator('\n').enumerate() {
            // Bounded SDK10.0.405/C.UTF8 LF rendering. Never stitch streams/records.
            require(!line.chars().any(|c| c.is_control() && c != '\t'), "Unsupported diagnostic rendering")?;
            if line == "Build FAILED." {
                summary_headers += 1;
                require(summary_headers == 1, "Repeated failure summary header")?;
                summary = true;
                continue;
            }
            if !line.to_ascii_lowercase().contains("error") { continue; }
            if let Some(count) = line.trim_matches([' ', '\t']).strip_suffix(" Error(s)") {
                if !count.is_empty() && count.bytes().all(|b| b.is_ascii_digit()) {
                    let count: usize = count.parse()?;
                    require(footer.replace(count).is_none() && count == expected.len(),
                        "Wrong or repeated numeric error footer")?;
                    footer_in_summary = summary;
                    continue;
                }
            }
            let (location, tail) = line.split_once("): error ").ok_or("Unparsed package error")?;
            let (printed_source, position) = location.rsplit_once('(').ok_or("Missing error location")?;
            let (row, column) = position.split_once(',').ok_or("Missing error column")?;
            require(!row.is_empty() && !column.is_empty()
                && row.bytes().chain(column.bytes()).all(|b| b.is_ascii_digit()), "Invalid error location")?;
            let row: usize = row.parse()?;
            let column: usize = column.parse()?;
            let (id, tail) = tail.split_once(": ").ok_or("Missing error ID/message")?;
            let (message, printed_project) = tail.rsplit_once(" [").ok_or("Missing error project")?;
            let printed_project = printed_project.strip_suffix(']').ok_or("Malformed error project")?;
            require(diagnostic_path(cwd, printed_source)? == source
                && diagnostic_path(cwd, printed_project)? == project, "Wrong package error owner")?;
            let cause = json!({"id":id,"line":row,"column":column,"message":message});
            let cause_index = expected.iter().position(|e| *e == cause).ok_or("Unexpected package error cause")?;
            let seen = if summary { &mut summaries } else { &mut originals };
            require(seen.insert(cause_index, line.to_string()).is_none(), "Duplicate original or summary error")?;
            records.push(json!({"stream":stream,"stream_line":index+1,"cause":cause,
                "source":source,"project":project,"severity":"error","raw":line,
                "disposition":if summary {"summary-copy"} else {"original"}}));
        }
    }
    require(originals.len() == expected.len(), "Missing original package error cause")?;
    for (index, copy) in &summaries {
        require(originals.get(index) == Some(copy), "Nonidentical failure-summary error")?;
    }
    require(summary_headers == 0 || (summaries.len() == expected.len() && footer_in_summary),
        "Incomplete failure summary or missing summary footer")?;
    Ok(json!({"records":records,"originals":originals.len(),"summary_copies":summaries.len()}))
}

pub fn run(root: &Path, args: &[String]) -> Result<(), Box<dyn Error>> {
    let (pc, cc) = configurations(args)?;
    // Options have already been validated for uniqueness, values and pairing.
    let explicit_version = args[1..].chunks_exact(2)
        .find(|pair| pair[0] == "--package-version")
        .map(|pair| pair[1].as_str());
    let version = explicit_version.unwrap_or(VERSION);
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
    let mut evidence = PackageEvidence::new(&output)?;
    evidence.write("work-directory.txt", format!("{}\n", work.display()).as_bytes())?;
    let feed = output.join("feed");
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
    let parent_environment = ["HOME", "DOTNET_CLI_HOME", "TMPDIR", "LANG", "LC_ALL"]
        .map(|key| (key, std::env::var(key).ok()));
    evidence.save("stage-plan.json", &json!({
        "package_version":version,
        "ordered_stages":["pack-CoreXml","pack-CoreXml.SourceGeneration",
            "consumer-restore","consumer-build","consumer-run","missing-analyzer-restore",
            "missing-analyzer-build","invalid-setting-restore","invalid-setting-build"],
        "unrun":"Any stage absent from commands.json was not attempted; no automatic retry",
        "environment":"capture.envs supplies overrides, NOT env_clear; parent owns cleared allowlist/private HOME/CLIHOME/TMP launch",
        "overrides":env,
        "parent_environment":parent_environment,
        "retained_bytes":"retained-by-sha256/<sha256>; manifests preserve paths/modes/membership",
        "boundary":"Trusted local filesystem byte consistency, not authentication, sandboxing or crash atomicity"
    }))?;
    let mut pins = Vec::new();
    let tool = std::env::current_exe()?;
    required_package_input(&tool, false)?;
    require(fs::read(&tool)?.starts_with(b"\x7fELF"), "Package tool must be an ELF executable")?;
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        require(fs::metadata(&tool)?.permissions().mode() & 0o111 != 0,
            "Package tool is not executable")?;
    }
    pin_package_path(&tool, false, &mut evidence, "tool", &mut pins)?;
    for (label, path, inputs_only, directory) in [
        ("readme", root.join("README.md"), false, false),
        ("sdk-selection", root.join("global.json"), false, false),
        ("build-props", root.join("Directory.Build.props"), false, false),
        ("tool-source", root.join("tools/stx-workflow/src"), false, true),
        ("tool-fixtures", root.join("tools/stx-workflow/fixtures"), false, true),
        ("tool-project", root.join("tools/stx-workflow/Cargo.toml"), false, false),
        ("tool-dependencies", root.join("tools/stx-workflow/Cargo.lock"), false, false),
        ("runtime-source", root.join("src").join(RUNTIME), true, true),
        // Both role-specific source fences now point to Core-owned directories
        // also covered by the runtime-source membership fence.
        ("reader-source", root.join("src/CoreXml/Internal/Reader"), true, true),
        ("writer-source", root.join("src/CoreXml/Internal/Writer"), true, true),
        ("generator-source", root.join("src").join(GENERATOR), true, true),
    ] {
        required_package_input(&path, directory)?;
        pin_package_path(&path, inputs_only, &mut evidence, label, &mut pins)?;
    }
    for relative in [
        "tools/stx-workflow/src/main.rs", "tools/stx-workflow/src/packages.rs",
        "tools/stx-workflow/src/process.rs", "tools/stx-workflow/fixtures/consumer.cs",
        "tools/stx-workflow/fixtures/invalid.cs", "src/CoreXml/CoreXml.csproj",
        "src/CoreXml/README.md",
        "src/CoreXml/DOTNET-LICENSE.txt",
        "src/CoreXml/Internal/Reader/Utf16ConformanceXmlReader.cs",
        "src/CoreXml/Internal/Reader/Utf16ConformanceXmlReader.Navigation.cs",
        "src/CoreXml/Internal/Reader/ReaderNamespaceContext.cs",
        "src/CoreXml/Dtd/DtdModel.cs",
        "src/CoreXml/Dtd/InternalSubsetReader.cs",
        "src/CoreXml/Dtd/InternalSubsetReader.Attributes.cs",
        "src/CoreXml/Dtd/InternalSubsetReader.Elements.cs",
        "src/CoreXml/Dtd/InternalSubsetReader.Entities.cs",
        "src/CoreXml/Dtd/InternalSubsetReader.Markup.cs",
        "src/CoreXml/Dtd/InternalSubsetReader.Notations.cs",
        "src/CoreXml/Internal/Reader/ParserContracts.cs",
        "src/CoreXml/Internal/Reader/Utf16ParserInput.cs",
        "src/CoreXml/Internal/Reader/XmlStreamTextReader.cs",
        "src/CoreXml/Internal/Reader/PROVENANCE.md",
        "src/CoreXml/Internal/Reader/DOTNET-LICENSE.txt",
        "src/CoreXml/Internal/Writer/CoreUtf8XmlWriter.cs",
        "src/CoreXml/XmlSerializer.cs", "src/CoreXml/Serialization/Attributes.cs",
        "src/CoreXml/Serialization/Metadata/XmlTypeInfo.cs",
        "src/CoreXml.SourceGeneration/CoreXml.SourceGeneration.csproj",
        "src/CoreXml.SourceGeneration/README.md",
        "src/CoreXml.SourceGeneration/XmlSerializerGenerator.cs",
    ] {
        required_package_input(&root.join(relative), false)?;
    }
    for name in [RUNTIME, GENERATOR] {
        let selected = root.join("src").join(name).join("bin").join(&pc);
        required_package_input(&selected, true)?;
        let tfms: &[&str] = if name == RUNTIME {
            &["net10.0", "net11.0"]
        } else {
            &["net10.0"]
        };
        for tfm in tfms {
            for extension in ["dll", "pdb"] {
                required_package_input(&selected.join(tfm).join(format!("{name}.{extension}")), false)?;
            }
        }
        pin_package_path(&selected, false, &mut evidence,
            &format!("{name}-selected-PE-PDB"), &mut pins)?;
    }
    let bundled_analyzers = root
        .join("src")
        .join("CoreXml.CodeFixes")
        .join("bin")
        .join(&pc)
        .join("netstandard2.0");
    required_package_input(&bundled_analyzers, true)?;
    for analyzer_dll in ["CoreXml.Analyzers.dll", "CoreXml.CodeFixes.dll"] {
        required_package_input(&bundled_analyzers.join(analyzer_dll), false)?;
    }
    pin_package_path(
        &bundled_analyzers,
        false,
        &mut evidence,
        "bundled-analyzers-selected-PE",
        &mut pins,
    )?;
    let mut commands = Vec::new();
    let mut packages = Vec::new();
    for name in [RUNTIME, GENERATOR] {
        let expected_dlls: Vec<(String, PathBuf)> = if name == GENERATOR {
            vec![(
                format!("analyzers/dotnet/cs/{name}.dll"),
                root.join("src")
                    .join(name)
                    .join("bin")
                    .join(&pc)
                    .join("net10.0")
                    .join(format!("{name}.dll")),
            )]
        } else {
            let mut runtime_dlls: Vec<(String, PathBuf)> = ["net10.0", "net11.0"]
                .into_iter()
                .map(|tfm| {
                    (
                        format!("lib/{tfm}/{name}.dll"),
                        root.join("src")
                            .join(name)
                            .join("bin")
                            .join(&pc)
                            .join(tfm)
                            .join(format!("{name}.dll")),
                    )
                })
                .collect();
            for analyzer_dll in ["CoreXml.Analyzers.dll", "CoreXml.CodeFixes.dll"] {
                runtime_dlls.push((
                    format!("analyzers/dotnet/cs/{analyzer_dll}"),
                    bundled_analyzers.join(analyzer_dll),
                ));
            }
            runtime_dlls
        };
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
            format!("-p:PackageVersion={version}"),
        ];
        if explicit_version.is_some() {
            // The parent must restore/build with matching Version/PackageVersion first;
            // these --no-build pack properties do not prove assembly metadata.
            a.insert(a.len() - 1, format!("-p:Version={version}"));
        }
        check_package_pins(&pins)?;
        command_with_evidence(
            root,
            &output,
            &mut evidence,
            &mut commands,
            &format!("pack-{name}"),
            a.drain(..).collect(),
            None,
            &env,
            180,
            None,
        )?;
        check_package_pins(&pins)?;
        let nupkg = feed.join(format!("{name}.{version}.nupkg"));
        pin_package_path(&nupkg, false, &mut evidence, &format!("{name}-package"), &mut pins)?;
        let package_bytes = fs::read(&nupkg)?;
        let mut zip = ZipArchive::new(std::io::Cursor::new(&package_bytes))?;
        crate::zip_guard::unique(&package_bytes, &mut zip)?;
        let names = (0..zip.len())
            .map(|i| Ok(zip.by_index(i)?.name()?.into_owned()))
            .collect::<Result<Vec<_>, zip::result::ZipError>>()?;
        let mut actual_dlls: Vec<String> = names
            .iter()
            .filter(|n| n.ends_with(".dll"))
            .cloned()
            .collect();
        actual_dlls.sort();
        let mut expected_dll_names: Vec<String> =
            expected_dlls.iter().map(|(path, _)| path.clone()).collect();
        expected_dll_names.sort();
        require(
            actual_dlls == expected_dll_names,
            format!("Unexpected DLL payload: {names:?}"),
        )?;
        let mut ns = Vec::new();
        zip.by_name(&format!("{name}.nuspec"))?
            .read_to_end(&mut ns)?;
        let expected_description = project_description(root, name)?;
        let (description, repository) = nuspec(&ns, name, version, &expected_description)?;
        require(
            names.iter().filter(|n| n.as_str() == "README.md").count() == 1,
            format!("Package must contain exactly one root README.md: {name}"),
        )?;
        let mut readme = Vec::new();
        zip.by_name("README.md")?.read_to_end(&mut readme)?;
        require(
            readme == fs::read(root.join("src").join(name).join("README.md"))?,
            format!("Package readme differs from src/{name}/README.md"),
        )?;
        if name == RUNTIME {
            require(
                names.iter().filter(|n| n.as_str() == "DOTNET-LICENSE.txt").count() == 1,
                "Core package must contain exactly one root DOTNET-LICENSE.txt",
            )?;
            let mut notice = Vec::new();
            zip.by_name("DOTNET-LICENSE.txt")?.read_to_end(&mut notice)?;
            require(
                notice == fs::read(root.join("src/CoreXml/DOTNET-LICENSE.txt"))?
                    && notice == fs::read(root.join("src/CoreXml/Internal/Reader/DOTNET-LICENSE.txt"))?,
                "Core package MIT notice differs from runtime or reader source notice",
            )?;
        }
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
        for (dll, built) in &expected_dlls {
            let mut payload = Vec::new();
            zip.by_name(dll)?.read_to_end(&mut payload)?;
            require(
                payload == fs::read(built)?,
                format!("Package payload differs from built DLL: {dll}"),
            )?;
        }
        packages.push(json!({"id":name,"version":version,"sha256":sha(&fs::read(nupkg)?),"files":names,"dll":expected_dll_names[0],"dlls":expected_dll_names,"readme_sha256":sha(&readme),"repository":repository,"description":description}));
    }
    let config_path = work.join("NuGet.Config");
    fs::write(
        &config_path,
        format!(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><packageSources><clear/><add key=\"local\" value=\"{}\"/></packageSources><packageSourceMapping><clear/></packageSourceMapping><fallbackPackageFolders><clear/></fallbackPackageFolders></configuration>",
            xml_escape(&feed.display().to_string())
        ),
    )?;
    let consumer_global_json = work.join("global.json");
    fs::write(
        &consumer_global_json,
        "{\"sdk\":{\"version\":\"10.0.405\",\"rollForward\":\"latestPatch\"}}\n",
    )?;
    pin_package_path(&feed, false, &mut evidence, "complete-feed", &mut pins)?;
    pin_package_path(&config_path, false, &mut evidence, "nuget-config", &mut pins)?;
    pin_package_path(&consumer_global_json, false, &mut evidence, "consumer-global-json", &mut pins)?;
    let props = [
        "-p:NuGetAudit=false",
        "-p:UseSharedCompilation=false",
        "-p:DisableImplicitLibraryPacksFolder=true",
        "-p:DisableImplicitNuGetFallbackFolder=true",
        "-p:ImportDirectoryBuildProps=false",
        "-p:ImportDirectoryBuildTargets=false",
        "-p:ImportDirectoryPackagesProps=false",
    ];
    for (name, source, analyzer, diag) in [
        ("consumer", CONSUMER, true, None),
        ("missing-analyzer", CONSUMER, false, Some("CS0534")),
        ("invalid-setting", INVALID, true, Some("CXMLG005")),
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
            ("NoWarn", "$(NoWarn);CXML1004;CXML2001;CXML2051"),
            ("RuntimeFrameworkVersion", "10.0.16"),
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
                    "<PackageReference Include=\"{id}\" Version=\"{version}\"{extra}/>"
                ));
            }
        }
        project.push_str("</ItemGroup></Project>");
        fs::write(dir.join("Consumer.csproj"), project)?;
        let proj = dir.join("Consumer.csproj");
        pin_package_path(&dir, true, &mut evidence, &format!("{name}-pre-use-inputs"), &mut pins)?;
        evidence.save(&format!("{name}-pre-restore-membership.json"),
            &package_snapshot(&dir, false)?)?;
        let mut restore = vec![
            "restore".into(),
            proj.display().to_string(),
            "--configfile".into(),
            config_path.display().to_string(),
        ];
        restore.extend(props.iter().map(|x| x.to_string()));
        check_package_pins(&pins)?;
        command_with_evidence(
            &work,
            &output,
            &mut evidence,
            &mut commands,
            &format!("{name}-restore"),
            restore,
            None,
            &env,
            180,
            None,
        )?;
        check_package_pins(&pins)?;
        let restored = evidence.retain(&dir, false)?;
        evidence.save(&format!("{name}-post-restore-membership.json"), &restored)?;
        pin_package_path(&dir.join("obj/project.assets.json"), false, &mut evidence,
            &format!("{name}-assets"), &mut pins)?;
        let assets: Value =
            serde_json::from_slice(&fs::read(dir.join("obj/project.assets.json"))?)?;
        let expected = if analyzer {
            vec![
                format!("{RUNTIME}/{version}"),
                format!("{GENERATOR}/{version}"),
            ]
        } else {
            vec![format!("{RUNTIME}/{version}")]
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
        check_package_pins(&pins)?;
        evidence.save(&format!("{name}-pre-build-membership.json"), &restored)?;
        command_with_evidence(
            &work,
            &output,
            &mut evidence,
            &mut commands,
            &format!("{name}-build"),
            build,
            diag,
            &env,
            180,
            Some((&dir, &restored)),
        )?;
        check_package_pins(&pins)?;
        // Freeze full case membership immediately, before inspecting or executing any outputs.
        pin_package_path(&dir, false, &mut evidence, &format!("{name}-post-build-outputs"), &mut pins)?;
        let binary = dir.join("bin").join(&cc).join("net10.0");
        if diag.is_some() {
            negative_dll_absent(&dir, &cc, name)?;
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
            check_package_pins(&pins)?;
            let log = command_with_evidence(
                root,
                &output,
                &mut evidence,
                &mut commands,
                "consumer-run",
                vec![binary.join("Consumer.dll").display().to_string()],
                None,
                &env,
                180,
                None,
            )?;
            check_package_pins(&pins)?;
            require(success_markers(&log), "Consumer success markers differ")?;
        }
    }
    check_package_pins(&pins)?;
    for entry in &commands {
        for (file, expected) in entry["retained_evidence"].as_object().ok_or("Missing command evidence pins")? {
            require(package_snapshot(&output.join(file), false)? == *expected,
                format!("Command evidence changed: {file}"))?;
        }
    }
    for name in ["missing-analyzer", "invalid-setting"] {
        negative_dll_absent(&work.join(name), &cc, name)?;
    }
    evidence.check()?;
    check_command_index(&output, &commands)?;
    evidence.save("terminal-integrity.json", &json!({"unchanged":true,
        "pinned_paths":pins.iter().map(|(path, _, _)| path).collect::<Vec<_>>(),
        "selected_consumer_configuration":cc,"negative_dll_absent":true}))?;
    evidence.save(
        "result.json",
        &json!({"package_version":version,"packages":packages,"commands":commands,"work_directory":work.display().to_string(),"package_configuration":pc,"consumer_configuration":cc,"consumer":"passed","negative_controls":["CS0534","CXMLG005"],"scope":"Local SDK10.0.405/net10.0 package consumption only; no publication, host matrix, trim or AOT acceptance"}),
    )?;
    check_package_pins(&pins)?;
    evidence.check()?;
    check_command_index(&output, &commands)?;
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
#[cfg(test)]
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
    let mut evidence = PackageEvidence::new(out)?;
    command_with_evidence(root, out, &mut evidence, commands, name, args, diagnostic, env, timeout_secs, None)
}

fn command_with_evidence(
    root: &Path,
    out: &Path,
    evidence: &mut PackageEvidence,
    commands: &mut Vec<Value>,
    name: &str,
    args: Vec<String>,
    diagnostic: Option<&str>,
    env: &[(String, String)],
    timeout_secs: u64,
    pre_use_case: Option<(&Path, &Value)>,
) -> Result<String, Box<dyn Error>> {
    evidence.check()?;
    check_command_index(out, commands)?;
    let argv = std::iter::once("dotnet".to_string())
        .chain(args.iter().cloned())
        .collect::<Vec<_>>();
    let negative = if diagnostic.is_some() {
        let expected = negative_causes(name)?;
        let project = diagnostic_path(root, args.get(1).ok_or("Missing negative project argument")?)?;
        require(project.file_name().is_some_and(|n| n == "Consumer.csproj"), "Wrong negative project")?;
        let dir = project.parent().ok_or("Missing negative directory")?;
        let (fixture, expected_hash) = if name == "missing-analyzer-build" {
            (CONSUMER, "426d49a05e9e374e9abdfd89d91a81e4304aa4a2daa506c3713346b370543aba")
        } else {
            (INVALID, "852a25c21cb3d787aa0b912499479f9217cd4c75ac299d6060f26ccc2881b961")
        };
        require(sha(fixture.as_bytes()) == expected_hash
            && fs::read(dir.join("Program.cs"))? == fixture.as_bytes(), "Negative source pin differs")?;
        let inputs = package_snapshot(dir, true)?;
        evidence.save(&format!("{name}-negative-expected.json"), &json!({
            "causes":expected,"source":dir.join("Program.cs"),"project":project,"cwd":root,
            "source_sha256":expected_hash,"pre_use_inputs":inputs,"exit_code":1,
            "duplicates":"Each original exactly once; at most one byte-identical Build FAILED summary copy",
            "streams":"Strict UTF8, separately parsed complete LF records"
        }))?;
        evidence.retain(&out.join(format!("{name}-negative-expected.json")), false)?;
        Some((project, expected, inputs))
    } else {
        None
    };
    let mut entry = json!({"name":name,"arguments":args,"command":argv,"cwd":root.display().to_string(),"environment_overrides":env,"timeout_seconds":timeout_secs,"expected_diagnostic":diagnostic,"exit_code":null,"timed_out":false,"duration_seconds":null});
    check_command_index(out, commands)?;
    commands.push(entry.clone());
    evidence.save("commands.json", &json!(commands))?;
    check_command_index(out, commands)?;
    evidence.before_capture(name)?;
    if let Some((case, expected)) = pre_use_case {
        require(package_snapshot(case, false)? == *expected,
            format!("Restored consumer pre-build state changed: {}", case.display()))?;
    }
    let captured = crate::process::capture_with_env(root, out, name, &argv, timeout_secs, env);
    evidence.after_capture(name)?;
    check_command_index(out, commands)?;
    let terminal: Value =
        serde_json::from_slice(&fs::read(out.join(format!("{name}-exit.json")))?)?;
    entry.as_object_mut().unwrap().extend(
        terminal
            .as_object()
            .ok_or("Invalid capture terminal")?
            .clone(),
    );
    check_command_index(out, commands)?;
    *commands.last_mut().unwrap() = entry;
    evidence.save("commands.json", &json!(commands))?;
    let receipt = captured?;
    let stdout = fs::read(&receipt.stdout)?;
    let stderr = fs::read(&receipt.stderr)?;
    if receipt.timed_out {
        let partial =
            String::from_utf8_lossy(&stdout).into_owned() + &String::from_utf8_lossy(&stderr);
        evidence.write(&format!("{name}.log"), partial.as_bytes())?;
        return Err(format!(
            "{name} timed out; retained partial output in {}",
            out.display()
        )
        .into());
    }
    let stdout = String::from_utf8(stdout)?;
    let stderr = String::from_utf8(stderr)?;
    let rendered = stdout.clone() + &stderr;
    evidence.write(&format!("{name}.log"), rendered.as_bytes())?;
    require(
        receipt.exit_code == Some(if negative.is_some() { 1 } else { 0 })
            && terminal["streams_complete"] == true
            && terminal["timed_out"] == false
            && terminal["stdout_kind"] == "bytes" && terminal["stderr_kind"] == "bytes"
            && terminal.get("signal") == Some(&Value::Null)
            && terminal.get("exception").is_none(),
        format!("{name} failed acceptance; see {}", out.join(format!("{name}.log")).display()),
    )?;
    if let Some((project, expected, inputs)) = negative {
        require(package_snapshot(project.parent().ok_or("Missing negative directory")?, true)? == inputs,
            "Negative inputs changed during invocation")?;
        let records = negative_records(&stdout, &stderr, root, &project, &expected)?;
        evidence.save(&format!("{name}-negative-accepted.json"), &json!({
            "scope":"Diagnostic records only; selected DLL/case/terminal checks remain required",
            "accepted":records
        }))?;
    }
    let mut retained = BTreeMap::new();
    for suffix in ["attempt.json", "group.json", "exit.json", "stdout.bin", "stderr.bin"] {
        let file = format!("{name}-{suffix}");
        require(fs::symlink_metadata(out.join(&file))?.is_file(), "Missing command receipt")?;
        retained.insert(file.clone(), evidence.retain(&out.join(&file), false)?);
    }
    if diagnostic.is_some() {
        for suffix in ["negative-expected.json", "negative-accepted.json"] {
            let file = format!("{name}-{suffix}");
            retained.insert(file.clone(), evidence.retain(&out.join(&file), false)?);
        }
    }
    check_command_index(out, commands)?;
    commands.last_mut().ok_or("Missing command index entry")?["retained_evidence"] = json!(retained);
    evidence.save("commands.json", &json!(commands))?;
    evidence.check()?;
    check_command_index(out, commands)?;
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
            "protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true };\nnew global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;"
        } else if name == "PackageFormatDefaultContext" || name == "PackageFormatMetadataContext" {
            "protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { WriteIndented = true, IndentCharacter = '\\t', IndentSize = 1, NewLine = \"\\r\\n\" };\nnew global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>(\"layout\", static () => new global::PackageLayoutRecord(), new global::CoreXml.Serialization.Metadata.XmlPropertyInfo[] {\npublic global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;"
        } else {
            "protected override global::CoreXml.XmlSerializerOptions? CreateGeneratedOptions() => new global::CoreXml.XmlSerializerOptions { DictionaryKeyPolicy = global::CoreXml.XmlNamingPolicy.SnakeCaseLower };"
        };
        let source = format!("partial class {name}\n{{\n{body}\n}}");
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
                    "new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord>",
                    "new global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::WrongLayoutRecord>",
                ),
                sources[i].replace("new global::PackageLayoutRecord()", "new global::WrongLayoutRecord()"),
                sources[i].replace(
                    "public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::PackageLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;",
                    "public global::CoreXml.Serialization.Metadata.XmlTypeInfo<global::WrongLayoutRecord> PackageLayoutRecord => __xmlInfo0.Value;",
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
