//! Package mock inputs only: never compiler, PE/PDB or package acceptance evidence.
use std::{fs, path::Path};

// Exact linked-source and notice closure required by packages.rs; source bytes only.
pub const LINKED_PACKAGE_INPUTS: &[(&str, &[u8])] = &[
    ("src/CoreXml/DOTNET-LICENSE.txt", include_bytes!("../../../../src/CoreXml/DOTNET-LICENSE.txt")),
    ("src/CoreXml/Internal/Reader/Utf16ConformanceXmlReader.cs", include_bytes!("../../../../src/CoreXml/Internal/Reader/Utf16ConformanceXmlReader.cs")),
    ("src/CoreXml/Internal/Reader/Utf16ConformanceXmlReader.Navigation.cs", include_bytes!("../../../../src/CoreXml/Internal/Reader/Utf16ConformanceXmlReader.Navigation.cs")),
    ("src/CoreXml/Internal/Reader/ReaderNamespaceContext.cs", include_bytes!("../../../../src/CoreXml/Internal/Reader/ReaderNamespaceContext.cs")),
    ("src/CoreXml/Dtd/DtdModel.cs", include_bytes!("../../../../src/CoreXml/Dtd/DtdModel.cs")),
    ("src/CoreXml/Dtd/InternalSubsetReader.cs", include_bytes!("../../../../src/CoreXml/Dtd/InternalSubsetReader.cs")),
    ("src/CoreXml/Dtd/InternalSubsetReader.Attributes.cs", include_bytes!("../../../../src/CoreXml/Dtd/InternalSubsetReader.Attributes.cs")),
    ("src/CoreXml/Dtd/InternalSubsetReader.Elements.cs", include_bytes!("../../../../src/CoreXml/Dtd/InternalSubsetReader.Elements.cs")),
    ("src/CoreXml/Dtd/InternalSubsetReader.Entities.cs", include_bytes!("../../../../src/CoreXml/Dtd/InternalSubsetReader.Entities.cs")),
    ("src/CoreXml/Dtd/InternalSubsetReader.Markup.cs", include_bytes!("../../../../src/CoreXml/Dtd/InternalSubsetReader.Markup.cs")),
    ("src/CoreXml/Dtd/InternalSubsetReader.Notations.cs", include_bytes!("../../../../src/CoreXml/Dtd/InternalSubsetReader.Notations.cs")),
    ("src/CoreXml/Internal/Reader/ParserContracts.cs", include_bytes!("../../../../src/CoreXml/Internal/Reader/ParserContracts.cs")),
    ("src/CoreXml/Internal/Reader/Utf16ParserInput.cs", include_bytes!("../../../../src/CoreXml/Internal/Reader/Utf16ParserInput.cs")),
    ("src/CoreXml/Internal/Reader/XmlStreamTextReader.cs", include_bytes!("../../../../src/CoreXml/Internal/Reader/XmlStreamTextReader.cs")),
    ("src/CoreXml/Internal/Reader/PROVENANCE.md", include_bytes!("../../../../src/CoreXml/Internal/Reader/PROVENANCE.md")),
    ("src/CoreXml/Internal/Reader/DOTNET-LICENSE.txt", include_bytes!("../../../../src/CoreXml/Internal/Reader/DOTNET-LICENSE.txt")),
    ("src/CoreXml/Internal/Writer/CoreUtf8XmlWriter.cs", include_bytes!("../../../../src/CoreXml/Internal/Writer/CoreUtf8XmlWriter.cs")),
];

pub fn package_inputs(root: &Path, configuration: &str) {
    for (relative, bytes) in [
        ("README.md", b"fixture readme".as_slice()),
        ("global.json", include_bytes!("../../../../global.json").as_slice()),
        ("Directory.Build.props", include_bytes!("../../../../Directory.Build.props").as_slice()),
        ("tools/stx-workflow/Cargo.toml", include_bytes!("../../Cargo.toml").as_slice()),
        ("tools/stx-workflow/Cargo.lock", include_bytes!("../../Cargo.lock").as_slice()),
        ("tools/stx-workflow/src/main.rs", include_bytes!("../../src/main.rs").as_slice()),
        ("tools/stx-workflow/src/packages.rs", include_bytes!("../../src/packages.rs").as_slice()),
        ("tools/stx-workflow/src/process.rs", include_bytes!("../../src/process.rs").as_slice()),
        ("tools/stx-workflow/fixtures/consumer.cs", include_bytes!("../../fixtures/consumer.cs").as_slice()),
        ("tools/stx-workflow/fixtures/invalid.cs", include_bytes!("../../fixtures/invalid.cs").as_slice()),
        ("src/CoreXml/CoreXml.csproj", include_bytes!("../../../../src/CoreXml/CoreXml.csproj").as_slice()),
        ("src/CoreXml/README.md", b"fixture readme".as_slice()),
        ("src/CoreXml/XmlSerializer.cs", include_bytes!("../../../../src/CoreXml/XmlSerializer.cs").as_slice()),
        ("src/CoreXml/Serialization/Attributes.cs", include_bytes!("../../../../src/CoreXml/Serialization/Attributes.cs").as_slice()),
        ("src/CoreXml/Serialization/Metadata/XmlTypeInfo.cs", include_bytes!("../../../../src/CoreXml/Serialization/Metadata/XmlTypeInfo.cs").as_slice()),
        ("src/CoreXml.SourceGeneration/CoreXml.SourceGeneration.csproj", include_bytes!("../../../../src/CoreXml.SourceGeneration/CoreXml.SourceGeneration.csproj").as_slice()),
        ("src/CoreXml.SourceGeneration/README.md", b"fixture readme".as_slice()),
        ("src/CoreXml.SourceGeneration/XmlSerializerGenerator.cs", include_bytes!("../../../../src/CoreXml.SourceGeneration/XmlSerializerGenerator.cs").as_slice()),
    ].into_iter().chain(LINKED_PACKAGE_INPUTS.iter().copied()) {
        let path = root.join(relative);
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(path, bytes).unwrap();
    }
    for name in ["CoreXml", "CoreXml.SourceGeneration"] {
        let tfms: &[&str] = if name == "CoreXml" {
            &["net10.0", "net11.0"]
        } else {
            &["net10.0"]
        };
        for tfm in tfms {
            let selected = root.join("src").join(name).join("bin").join(configuration).join(tfm);
            fs::create_dir_all(&selected).unwrap();
            // Match cli.rs::package's existing payload; these are deliberately NOT real PE/PDB images.
            fs::write(selected.join(format!("{name}.dll")), format!("{configuration}-{name}")).unwrap();
            fs::write(selected.join(format!("{name}.pdb")), format!("mock-PDB-{configuration}-{name}")).unwrap();
        }
    }
    let bundled = root.join("src/CoreXml.CodeFixes/bin").join(configuration).join("netstandard2.0");
    fs::create_dir_all(&bundled).unwrap();
    for dll in ["CoreXml.Analyzers.dll", "CoreXml.CodeFixes.dll"] {
        fs::write(bundled.join(dll), format!("{configuration}-CoreXml")).unwrap();
    }
}
