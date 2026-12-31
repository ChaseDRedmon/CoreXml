use crate::Result;
#[cfg(test)]
mod tests;
use quick_xml::{NsReader, XmlVersion, events::Event, name::ResolveResult};
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs,
    path::Path,
};

type Attributes = BTreeMap<String, String>;
const NS: &str = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
const COUNTERS: [&str; 16] = [
    "total",
    "executed",
    "passed",
    "failed",
    "error",
    "timeout",
    "aborted",
    "inconclusive",
    "passedButRunAborted",
    "notRunnable",
    "notExecuted",
    "disconnected",
    "warning",
    "completed",
    "inProgress",
    "pending",
];

#[derive(Debug, Clone)]
pub struct Report {
    pub identities: BTreeMap<String, Value>,
}

#[derive(Default)]
struct Definition {
    name: String,
    execution: Option<String>,
    method: Option<Attributes>,
}

fn xml_chars(text: &str) -> bool {
    text.chars().all(|c| matches!(c, '\u{9}' | '\u{a}' | '\u{d}' | '\u{20}'..='\u{d7ff}' | '\u{e000}'..='\u{fffd}' | '\u{10000}'..='\u{10ffff}'))
}

fn native_name(name: &str) -> bool {
    let bytes = name.as_bytes();
    bytes
        .first()
        .is_some_and(|b| b.is_ascii_alphabetic() || *b == b'_')
        && bytes
            .iter()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'-' | b'.'))
}

fn validate_identities(report: &Report) -> Result<()> {
    for (id, row) in &report.identities {
        let row = row.as_object().ok_or("Invalid TRX identity row")?;
        if id.trim().is_empty()
            || row.len() != 2
            || row
                .get("testName")
                .and_then(Value::as_str)
                .is_none_or(|s| s.trim().is_empty())
        {
            return Err("Invalid TRX identity ID/name".into());
        }
        let method = row
            .get("method")
            .and_then(Value::as_object)
            .ok_or("Missing TRX identity method")?;
        if method.len() != 3
            || ["adapterTypeName", "className", "name"].iter().any(|key| {
                method
                    .get(*key)
                    .and_then(Value::as_str)
                    .is_none_or(|s| s.trim().is_empty())
            })
        {
            return Err("Invalid TRX identity method attributes".into());
        }
    }
    Ok(())
}

fn required(a: &Attributes, key: &str) -> Result<String> {
    a.get(key)
        .filter(|s| !s.trim().is_empty())
        .cloned()
        .ok_or_else(|| format!("Missing TRX {key}").into())
}

pub fn check(path: &Path, expected: usize, code_base: &Path) -> Result<Report> {
    if !code_base.is_absolute() {
        return Err("Expected absolute TRX codeBase".into());
    }
    let bytes = fs::read(path)?;
    if !xml_chars(std::str::from_utf8(&bytes)?) {
        return Err("Invalid TRX XML character".into());
    }
    let mut reader = NsReader::from_reader(bytes.as_slice());
    reader.config_mut().check_comments = true;
    let mut declaration_possible = true;
    let mut stack = Vec::<String>::new();
    let mut roots = 0;
    let mut summary = false;
    let mut counters = None;
    let mut results = BTreeMap::<String, Attributes>::new();
    let mut definitions = BTreeMap::<String, Definition>::new();
    let mut entries = BTreeMap::<String, (String, String)>::new();
    let mut current: Option<String> = None;
    loop {
        let (namespace, event) = reader.read_resolved_event()?;
        let empty = matches!(&event, Event::Empty(_));
        if !matches!(&event, Event::Decl(_)) {
            declaration_possible = false;
        }
        match event {
            Event::Start(e) | Event::Empty(e) => {
                // ponytail: native VSTest uses unprefixed ASCII names; broaden only with profile fixtures.
                if !native_name(e.name().as_ref()) {
                    return Err("Unsupported TRX XML name".into());
                }
                let local = e.local_name().as_ref().to_owned();
                if !matches!(namespace, ResolveResult::Bound(uri) if uri.as_ref() == NS) {
                    return Err("Unexpected TRX namespace".into());
                }
                if stack.is_empty() {
                    roots += 1;
                    if roots != 1 || local != "TestRun" {
                        return Err("Expected one TRX TestRun root".into());
                    }
                }
                let mut quote = None;
                let mut separator_required = false;
                for &byte in e.attributes_raw().as_bytes() {
                    if let Some(delimiter) = quote {
                        if byte == delimiter {
                            quote = None;
                            separator_required = true;
                        }
                    } else if separator_required {
                        if !matches!(byte, b' ' | b'\t' | b'\r' | b'\n') {
                            return Err("Missing TRX attribute separator".into());
                        }
                        separator_required = false;
                    } else if matches!(byte, b'\'' | b'\"') {
                        quote = Some(byte);
                    }
                }
                let mut a = Attributes::new();
                for attribute in e.attributes() {
                    let attribute = attribute?;
                    if !native_name(attribute.key.as_ref()) || attribute.value.contains('<') {
                        return Err("Invalid native TRX attribute".into());
                    }
                    let name = attribute.key.as_ref().to_owned();
                    let value = attribute.normalized_value(XmlVersion::Explicit1_0)?.into_owned();
                    if !xml_chars(&value) || a.insert(name, value).is_some() {
                        return Err("Invalid or duplicate TRX attribute".into());
                    }
                }
                let mut path = stack.iter().map(String::as_str).collect::<Vec<_>>();
                path.push(&local);
                match path.as_slice() {
                    ["TestRun", "ResultSummary"] => {
                        if summary || required(&a, "outcome")? != "Completed" {
                            return Err("TRX ResultSummary must be unique and Completed".into());
                        }
                        summary = true;
                    }
                    ["TestRun", "ResultSummary", "Counters"] => {
                        if counters.replace(a).is_some() {
                            return Err("Duplicate TRX counters".into());
                        }
                    }
                    ["TestRun", "Results", "UnitTestResult"] => {
                        let id = required(&a, "testId")?;
                        if results.insert(id, a).is_some() {
                            return Err("Duplicate TRX result testId".into());
                        }
                    }
                    ["TestRun", "TestDefinitions", "UnitTest"] => {
                        let id = required(&a, "id")?;
                        let definition = Definition {
                            name: required(&a, "name")?,
                            ..Default::default()
                        };
                        if empty || definitions.insert(id.clone(), definition).is_some() {
                            return Err("Empty or duplicate TRX definition".into());
                        }
                        current = Some(id);
                    }
                    ["TestRun", "TestDefinitions", "UnitTest", "Execution"] => {
                        let definition = definitions
                            .get_mut(current.as_ref().ok_or("Execution without UnitTest")?)
                            .ok_or("Missing UnitTest")?;
                        if definition.execution.replace(required(&a, "id")?).is_some() {
                            return Err("Duplicate definition Execution".into());
                        }
                    }
                    ["TestRun", "TestDefinitions", "UnitTest", "TestMethod"] => {
                        let keys = ["codeBase", "adapterTypeName", "className", "name"];
                        if a.len() != 4 || keys.iter().any(|k| required(&a, k).is_err()) {
                            return Err("Invalid TRX TestMethod attributes".into());
                        }
                        if a["codeBase"]
                            != code_base.to_str().ok_or("Non-UTF8 expected codeBase")?
                        {
                            return Err("TRX codeBase mismatch".into());
                        }
                        let definition = definitions
                            .get_mut(current.as_ref().ok_or("TestMethod without UnitTest")?)
                            .ok_or("Missing UnitTest")?;
                        if definition.method.replace(a).is_some() {
                            return Err("Duplicate definition TestMethod".into());
                        }
                    }
                    ["TestRun", "TestEntries", "TestEntry"] => {
                        let id = required(&a, "testId")?;
                        if entries
                            .insert(
                                id,
                                (required(&a, "executionId")?, required(&a, "testListId")?),
                            )
                            .is_some()
                        {
                            return Err("Duplicate TRX TestEntry".into());
                        }
                    }
                    _ => {}
                }
                if !empty {
                    stack.push(local);
                }
            }
            Event::End(e) => {
                let local = e.local_name();
                let name = local.as_ref();
                if stack.pop().as_deref() != Some(name) {
                    return Err("Malformed TRX nesting".into());
                }
                if name == "UnitTest" {
                    current = None;
                }
            }
            Event::Text(text) => {
                let raw: &str = text.as_ref();
                if stack.is_empty()
                    && !raw
                        .bytes()
                        .all(|b| matches!(b, b' ' | b'\t' | b'\r' | b'\n'))
                {
                    return Err("Nonwhitespace outside TRX root".into());
                }
                if raw.contains("]]>") {
                    return Err("Invalid TRX character data".into());
                }
                let text = text.xml10_content();
                if !xml_chars(&text)
                    || (stack.is_empty()
                        && !text
                            .bytes()
                            .all(|b| matches!(b, b' ' | b'\t' | b'\r' | b'\n')))
                {
                    return Err("Invalid TRX text".into());
                }
            }
            Event::GeneralRef(reference) => {
                if stack.is_empty() {
                    return Err("Nonwhitespace outside TRX root".into());
                }
                let resolved = if let Some(ch) = reference.resolve_char_ref()? {
                    ch.to_string()
                } else {
                    quick_xml::escape::resolve_predefined_entity(reference.as_ref())
                        .map(str::to_owned)
                        .ok_or("Invalid TRX entity reference")?
                };
                if !xml_chars(&resolved) {
                    return Err("Invalid TRX text".into());
                }
            }
            Event::Decl(decl) => {
                let raw: &str = decl.as_ref();
                if !declaration_possible
                    || (raw != "xml version=\"1.0\" encoding=\"utf-8\""
                        && raw != "xml version=\"1.0\" encoding=\"UTF-8\"")
                {
                    return Err("Unsupported native TRX XML declaration".into());
                }
                declaration_possible = false;
            }
            Event::PI(_) => return Err("Processing instructions outside native TRX profile".into()),
            Event::CData(_) if stack.is_empty() => return Err("CDATA outside TRX root".into()),
            Event::DocType(_) => return Err("TRX DTD is forbidden".into()),
            Event::Eof => {
                if roots != 1 || !stack.is_empty() {
                    return Err("Incomplete TRX document".into());
                }
                break;
            }
            _ => {}
        }
    }
    let counters = counters.ok_or("Missing TRX counters")?;
    if !summary
        || counters.len() != COUNTERS.len()
        || COUNTERS.iter().any(|k| {
            counters.get(*k).is_none_or(|v| {
                v != &if ["total", "executed", "passed"].contains(k) {
                    expected.to_string()
                } else {
                    "0".into()
                }
            })
        })
    {
        return Err("TRX counters are not exactly all-passed".into());
    }
    if results.len() != expected || definitions.len() != expected || entries.len() != expected {
        return Err("TRX result/definition/entry count mismatch".into());
    }
    let mut executions = BTreeSet::new();
    let mut identities = BTreeMap::new();
    for (id, result) in results {
        if required(&result, "outcome")? != "Passed" {
            return Err("Nonpassed TRX result".into());
        }
        let execution = required(&result, "executionId")?;
        if !executions.insert(execution.clone()) {
            return Err("Duplicate TRX executionId".into());
        }
        let definition = definitions.remove(&id).ok_or("Orphan TRX result")?;
        let entry = entries.remove(&id).ok_or("Missing TRX TestEntry")?;
        if definition.execution.as_ref() != Some(&execution)
            || entry != (execution, required(&result, "testListId")?)
            || definition.name != required(&result, "testName")?
        {
            return Err("TRX execution/list/name link mismatch".into());
        }
        let mut method = definition.method.ok_or("Missing TestMethod")?;
        method.remove("codeBase");
        identities.insert(id, json!({"testName":definition.name,"method":method}));
    }
    Ok(Report { identities })
}

pub fn compare(old: &Report, new: &Report, additions: &BTreeMap<String, usize>) -> Result<()> {
    validate_identities(old)?;
    validate_identities(new)?;
    for (id, identity) in &old.identities {
        if new.identities.get(id) != Some(identity) {
            return Err(format!("Retired or changed TRX identity {id}").into());
        }
    }
    let mut actual = BTreeMap::<String, usize>::new();
    for (id, identity) in &new.identities {
        if !old.identities.contains_key(id) {
            let method = &identity["method"];
            let key = format!(
                "{}.{}",
                method["className"].as_str().ok_or("Missing TRX class")?,
                method["name"].as_str().ok_or("Missing TRX method")?
            );
            *actual.entry(key).or_default() += 1;
        }
    }
    if &actual != additions {
        return Err("Unexpected TRX addition name distribution".into());
    }
    Ok(())
}
