//! Package mock inputs only: never compiler, PE/PDB or package acceptance evidence.
use std::{fs, path::Path};

// Exact linked-source and notice closure required by packages.rs; source bytes only.
pub const LINKED_PACKAGE_INPUTS: &[(&str, &[u8])] = &[
    ("src/System.Text.Xml/DOTNET-LICENSE.txt", include_bytes!("../../../../src/System.Text.Xml/DOTNET-LICENSE.txt")),
    ("src/System.Text.Xml/Internal/Reader/StandardXmlReader.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/StandardXmlReader.cs")),
    ("src/System.Text.Xml/Internal/Reader/StandardXmlReader.Navigation.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/StandardXmlReader.Navigation.cs")),
    ("src/System.Text.Xml/Internal/Reader/ReaderNamespaceContext.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/ReaderNamespaceContext.cs")),
    ("src/System.Text.Xml/Dtd/DtdModel.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/DtdModel.cs")),
    ("src/System.Text.Xml/Dtd/InternalSubsetReader.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/InternalSubsetReader.cs")),
    ("src/System.Text.Xml/Dtd/InternalSubsetReader.Attributes.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/InternalSubsetReader.Attributes.cs")),
    ("src/System.Text.Xml/Dtd/InternalSubsetReader.Elements.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/InternalSubsetReader.Elements.cs")),
    ("src/System.Text.Xml/Dtd/InternalSubsetReader.Entities.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/InternalSubsetReader.Entities.cs")),
    ("src/System.Text.Xml/Dtd/InternalSubsetReader.Markup.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/InternalSubsetReader.Markup.cs")),
    ("src/System.Text.Xml/Dtd/InternalSubsetReader.Notations.cs", include_bytes!("../../../../src/System.Text.Xml/Dtd/InternalSubsetReader.Notations.cs")),
    ("src/System.Text.Xml/Internal/Reader/ParserContracts.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/ParserContracts.cs")),
    ("src/System.Text.Xml/Internal/Reader/ParserInput.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/ParserInput.cs")),
    ("src/System.Text.Xml/Internal/Reader/XmlStreamTextReader.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/XmlStreamTextReader.cs")),
    ("src/System.Text.Xml/Internal/Reader/PROVENANCE.md", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/PROVENANCE.md")),
    ("src/System.Text.Xml/Internal/Reader/DOTNET-LICENSE.txt", include_bytes!("../../../../src/System.Text.Xml/Internal/Reader/DOTNET-LICENSE.txt")),
    ("src/System.Text.Xml/Internal/Writer/CoreUtf8XmlWriter.cs", include_bytes!("../../../../src/System.Text.Xml/Internal/Writer/CoreUtf8XmlWriter.cs")),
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
        ("src/System.Text.Xml/System.Text.Xml.csproj", include_bytes!("../../../../src/System.Text.Xml/System.Text.Xml.csproj").as_slice()),
        ("src/System.Text.Xml/README.md", b"fixture readme".as_slice()),
        ("src/System.Text.Xml/XmlSerializer.cs", include_bytes!("../../../../src/System.Text.Xml/XmlSerializer.cs").as_slice()),
        ("src/System.Text.Xml/Serialization/Attributes.cs", include_bytes!("../../../../src/System.Text.Xml/Serialization/Attributes.cs").as_slice()),
        ("src/System.Text.Xml/Serialization/Metadata/XmlTypeInfo.cs", include_bytes!("../../../../src/System.Text.Xml/Serialization/Metadata/XmlTypeInfo.cs").as_slice()),
        ("src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj", include_bytes!("../../../../src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj").as_slice()),
        ("src/System.Text.Xml.SourceGeneration/README.md", b"fixture readme".as_slice()),
        ("src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.cs", include_bytes!("../../../../src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.cs").as_slice()),
    ].into_iter().chain(LINKED_PACKAGE_INPUTS.iter().copied()) {
        let path = root.join(relative);
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(path, bytes).unwrap();
    }
    for name in ["System.Text.Xml", "System.Text.Xml.SourceGeneration"] {
        let tfms: &[&str] = if name == "System.Text.Xml" {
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
    let bundled = root.join("src/System.Text.Xml.CodeFixes/bin").join(configuration).join("netstandard2.0");
    fs::create_dir_all(&bundled).unwrap();
    for dll in ["System.Text.Xml.Analyzers.dll", "System.Text.Xml.CodeFixes.dll"] {
        fs::write(bundled.join(dll), format!("{configuration}-System.Text.Xml")).unwrap();
    }
}
