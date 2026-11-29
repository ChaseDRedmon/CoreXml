//! Package mock inputs only: never compiler, PE/PDB or package acceptance evidence.
use std::{fs, path::Path};

// Exact linked-source and notice closure required by packages.rs; source bytes only.
pub const LINKED_PACKAGE_INPUTS: &[(&str, &[u8])] = &[
    ("src/System.Text.Xml/DOTNET-LICENSE.txt", include_bytes!("../../../../src/System.Text.Xml/DOTNET-LICENSE.txt")),
    ("experiments/System.Text.Xml.Reader/CandidateXmlReader.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/CandidateXmlReader.cs")),
    ("experiments/System.Text.Xml.Reader/CandidateXmlReader.Navigation.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/CandidateXmlReader.Navigation.cs")),
    ("experiments/System.Text.Xml.Reader/ReaderNamespaceContext.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/ReaderNamespaceContext.cs")),
    ("experiments/System.Text.Xml.Reader/DtdModel.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/DtdModel.cs")),
    ("experiments/System.Text.Xml.Reader/InternalSubsetReader.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/InternalSubsetReader.cs")),
    ("experiments/System.Text.Xml.Reader/InternalSubsetReader.Attributes.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/InternalSubsetReader.Attributes.cs")),
    ("experiments/System.Text.Xml.Reader/InternalSubsetReader.Elements.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/InternalSubsetReader.Elements.cs")),
    ("experiments/System.Text.Xml.Reader/InternalSubsetReader.Entities.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/InternalSubsetReader.Entities.cs")),
    ("experiments/System.Text.Xml.Reader/InternalSubsetReader.Markup.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/InternalSubsetReader.Markup.cs")),
    ("experiments/System.Text.Xml.Reader/InternalSubsetReader.Notations.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/InternalSubsetReader.Notations.cs")),
    ("experiments/System.Text.Xml.Reader/ParserContracts.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/ParserContracts.cs")),
    ("experiments/System.Text.Xml.Reader/ParserInput.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/ParserInput.cs")),
    ("experiments/System.Text.Xml.Reader/XmlStreamTextReader.cs", include_bytes!("../../../../experiments/System.Text.Xml.Reader/XmlStreamTextReader.cs")),
    ("experiments/System.Text.Xml.Reader/System.Text.Xml.Reader.csproj", include_bytes!("../../../../experiments/System.Text.Xml.Reader/System.Text.Xml.Reader.csproj")),
    ("experiments/System.Text.Xml.Reader/PROVENANCE.md", include_bytes!("../../../../experiments/System.Text.Xml.Reader/PROVENANCE.md")),
    ("experiments/System.Text.Xml.Reader/DOTNET-LICENSE.txt", include_bytes!("../../../../experiments/System.Text.Xml.Reader/DOTNET-LICENSE.txt")),
    ("experiments/System.Text.Xml.Writer/FifthEditionXmlWriter.cs", include_bytes!("../../../../experiments/System.Text.Xml.Writer/FifthEditionXmlWriter.cs")),
    ("experiments/System.Text.Xml.Writer/System.Text.Xml.Writer.csproj", include_bytes!("../../../../experiments/System.Text.Xml.Writer/System.Text.Xml.Writer.csproj")),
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
        ("src/System.Text.Xml/XmlSerializer.cs", include_bytes!("../../../../src/System.Text.Xml/XmlSerializer.cs").as_slice()),
        ("src/System.Text.Xml/Serialization/Attributes.cs", include_bytes!("../../../../src/System.Text.Xml/Serialization/Attributes.cs").as_slice()),
        ("src/System.Text.Xml/Serialization/Metadata/XmlTypeInfo.cs", include_bytes!("../../../../src/System.Text.Xml/Serialization/Metadata/XmlTypeInfo.cs").as_slice()),
        ("src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj", include_bytes!("../../../../src/System.Text.Xml.SourceGeneration/System.Text.Xml.SourceGeneration.csproj").as_slice()),
        ("src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.cs", include_bytes!("../../../../src/System.Text.Xml.SourceGeneration/XmlSerializerGenerator.cs").as_slice()),
    ].into_iter().chain(LINKED_PACKAGE_INPUTS.iter().copied()) {
        let path = root.join(relative);
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(path, bytes).unwrap();
    }
    for name in ["System.Text.Xml", "System.Text.Xml.SourceGeneration"] {
        let selected = root.join("src").join(name).join("bin").join(configuration).join("net10.0");
        fs::create_dir_all(&selected).unwrap();
        // Match cli.rs::package's existing payload; these are deliberately NOT real PE/PDB images.
        fs::write(selected.join(format!("{name}.dll")), format!("{configuration}-{name}")).unwrap();
        fs::write(selected.join(format!("{name}.pdb")), format!("mock-PDB-{configuration}-{name}")).unwrap();
    }
}
