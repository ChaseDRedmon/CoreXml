use super::*;
use std::sync::atomic::{AtomicUsize, Ordering};

const BASE: &str = "/repo/bin/Release/net10.0/Tests.dll";
static SERIAL: AtomicUsize = AtomicUsize::new(0);

fn document(ids: &[&str]) -> String {
    let n = ids.len().to_string();
    let counters = COUNTERS
        .iter()
        .map(|key| {
            format!(
                "{key}=\"{}\"",
                if ["total", "executed", "passed"].contains(key) {
                    &n
                } else {
                    "0"
                }
            )
        })
        .collect::<Vec<_>>()
        .join(" ");
    let results = ids.iter().map(|id| format!(r#"<UnitTestResult testId="{id}" executionId="e-{id}" testName="Example.Cases.A({id})" outcome="Passed" testListId="list"/>"#)).collect::<String>();
    let definitions = ids.iter().map(|id| format!(r#"<UnitTest id="{id}" name="Example.Cases.A({id})"><Execution id="e-{id}"/><TestMethod codeBase="{BASE}" adapterTypeName="executor://xunit/VsTestRunner3/netcore/" className="Example.Cases" name="A"/></UnitTest>"#)).collect::<String>();
    let entries = ids
        .iter()
        .map(|id| format!(r#"<TestEntry testId="{id}" executionId="e-{id}" testListId="list"/>"#))
        .collect::<String>();
    format!(
        r#"<?xml version="1.0" encoding="utf-8"?><TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>{results}</Results><TestDefinitions>{definitions}</TestDefinitions><TestEntries>{entries}</TestEntries><ResultSummary outcome="Completed"><Counters {counters}/></ResultSummary></TestRun>"#
    )
}

fn parse(xml: &str) -> Result<Report> {
    let dir = std::env::temp_dir().join(format!(
        "stx-trx-{}-{}",
        std::process::id(),
        SERIAL.fetch_add(1, Ordering::Relaxed)
    ));
    fs::create_dir(&dir)?;
    let path = dir.join("input.trx");
    fs::write(&path, xml)?;
    check(&path, 2, Path::new(BASE))
}

#[test]
fn native_trx_checks_and_identity_controls() {
    let xml = document(&["a", "b"]);
    let old = parse(&xml).unwrap();
    assert_eq!(
        old.identities,
        parse(&document(&["b", "a"])).unwrap().identities
    );
    assert!(parse(&format!("\u{feff}{xml}")).is_ok());
    let empty = BTreeMap::new();
    compare(&old, &old, &empty).unwrap();
    let mut new = old.clone();
    for i in 0..6 {
        let method = if i < 4 { "Negative" } else { "Positive" };
        new.identities.insert(format!("new-{i}"), json!({"testName":format!("Example.Cases.{method}({i})"),"method":{"adapterTypeName":"executor://xunit/VsTestRunner3/netcore/","className":"Example.Cases","name":method}}));
    }
    let additions = BTreeMap::from([
        ("Example.Cases.Negative".into(), 4),
        ("Example.Cases.Positive".into(), 2),
    ]);
    compare(&old, &new, &additions).unwrap();
    assert!(compare(&old, &new, &empty).is_err());
    let mut retired = new.clone();
    retired.identities.remove("a");
    assert!(compare(&old, &retired, &additions).is_err());
    let mut changed = new.clone();
    changed.identities.get_mut("a").unwrap()["method"]["adapterTypeName"] = json!("changed");
    assert!(compare(&old, &changed, &additions).is_err());
    let mut foreign_class = new.clone();
    foreign_class.identities.get_mut("new-0").unwrap()["method"]["className"] = json!("Elsewhere");
    assert!(compare(&old, &foreign_class, &additions).is_err());
    let bad_rows = [
        Value::Null,
        json!({"method":{"name":"A","className":"Example.Cases","adapterTypeName":"adapter"}}),
        json!({"testName":" ","method":{"name":"A","className":"Example.Cases","adapterTypeName":"adapter"}}),
        json!({"testName":"A","method":{"name":"A","className":"Example.Cases"}}),
        json!({"testName":"A","method":{"name":"A","className":"Example.Cases","adapterTypeName":null}}),
        json!({"testName":"A","method":{"name":"A","className":"Example.Cases","adapterTypeName":"adapter","codeBase":BASE}}),
    ];
    for row in bad_rows {
        let mut bad = old.clone();
        bad.identities.insert("a".into(), row.clone());
        assert!(compare(&bad, &bad, &empty).is_err(), "retained row: {row}");
        let mut bad = new.clone();
        bad.identities.insert("new-0".into(), row.clone());
        assert!(compare(&old, &bad, &additions).is_err(), "added row: {row}");
    }
    let mut blank = old.clone();
    let row = blank.identities.remove("a").unwrap();
    blank.identities.insert(" ".into(), row);
    assert!(compare(&blank, &blank, &empty).is_err());
    let mutations = [
        ("total", xml.replace("total=\"2\"", "total=\"1\"")),
        ("passed", xml.replace("passed=\"2\"", "passed=\"1\"")),
        (
            "completed",
            xml.replace("completed=\"0\"", "completed=\"1\""),
        ),
        ("missing counter", xml.replace(" completed=\"0\"", "")),
        (
            "extra counter",
            xml.replace("pending=\"0\"", "pending=\"0\" surprise=\"0\""),
        ),
        (
            "nonpassed",
            xml.replacen("outcome=\"Passed\"", "outcome=\"Skipped\"", 1),
        ),
        ("result ID", xml.replacen("testId=\"b\"", "testId=\"a\"", 1)),
        (
            "execution ID",
            xml.replacen("executionId=\"e-b\"", "executionId=\"e-a\"", 1),
        ),
        (
            "definition link",
            xml.replace("<Execution id=\"e-a\"/>", "<Execution id=\"wrong\"/>"),
        ),
        (
            "entry link",
            xml.replace(
                "<TestEntry testId=\"a\" executionId=\"e-a\"",
                "<TestEntry testId=\"a\" executionId=\"wrong\"",
            ),
        ),
        (
            "entry list",
            xml.replace(
                "<TestEntry testId=\"a\" executionId=\"e-a\" testListId=\"list\"",
                "<TestEntry testId=\"a\" executionId=\"e-a\" testListId=\"wrong\"",
            ),
        ),
        (
            "definition name",
            xml.replace(
                "id=\"a\" name=\"Example.Cases.A(a)\"",
                "id=\"a\" name=\"wrong\"",
            ),
        ),
        (
            "missing method attribute",
            xml.replace(
                " adapterTypeName=\"executor://xunit/VsTestRunner3/netcore/\"",
                "",
            ),
        ),
        (
            "extra method attribute",
            xml.replace(" name=\"A\"/>", " name=\"A\" extra=\"x\"/>"),
        ),
        (
            "wrong codebase",
            xml.replace(BASE, "/repo/bin/Debug/net10.0/Tests.dll"),
        ),
        (
            "nonexact codebase",
            xml.replace(BASE, "/repo/bin/Release/./net10.0/Tests.dll"),
        ),
        (
            "duplicate execution",
            xml.replace(
                "<Execution id=\"e-a\"/>",
                "<Execution id=\"e-a\"/><Execution id=\"e-a\"/>",
            ),
        ),
        ("missing method", xml.replace("<TestMethod ", "<Other ")),
        ("namespace", xml.replace("TeamTest/2010", "TeamTest/2009")),
        (
            "DTD",
            xml.replace("<TestRun ", "<!DOCTYPE TestRun []><TestRun "),
        ),
        ("malformed", xml.replace("</TestRun>", "")),
        (
            "bad comment",
            xml.replace("<Results>", "<!-- bad--comment --><Results>"),
        ),
        (
            "declaration inside root",
            xml.replace("<Results>", "<?xml version=\"1.0\"?><Results>"),
        ),
        (
            "duplicate declaration",
            format!("<?xml version=\"1.0\" encoding=\"utf-8\"?>{xml}"),
        ),
        (
            "bad attribute name",
            xml.replace("<Results>", "<Results bad&name=\"x\">"),
        ),
        (
            "attribute separator",
            xml.replace("outcome=\"Completed\"", "outcome=\"Completed\"x=\"1\""),
        ),
        ("outside reference", format!("{xml}&#32;")),
        ("outside hex reference", format!("{xml}&#xA;")),
        (
            "raw less-than",
            xml.replace("<Results>", "<Results x=\"<\">"),
        ),
        (
            "illegal reference",
            xml.replace("<Results>", "<Results x=\"&#0;\">"),
        ),
        ("illegal text", xml.replace("<Results>", "<Results>\0")),
        (
            "CDATA close in text",
            xml.replace("<Results>", "<Results>]]>"),
        ),
        ("outside CDATA", format!("{xml}<![CDATA[x]]>")),
        (
            "extra root",
            format!(
                "{xml}<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"/>"
            ),
        ),
    ];
    for (name, mutated) in mutations {
        assert!(parse(&mutated).is_err(), "accepted {name}");
    }
}
