# Reader, DTD & Naming Attribution Provenance

This file preserves license and specification provenance for `System.Text.Xml`'s owned reader, DTD, and naming-policy implementations.

## Current Placement

The owned reader and internal DTD implementation files live in `System.Text.Xml` and compile once into the core assembly:

- `src/System.Text.Xml/Internal/Reader/`: `StandardXmlReader.cs`, `StandardXmlReader.Navigation.cs`, `ReaderNamespaceContext.cs`, `ParserContracts.cs`, `ParserInput.cs`, and `XmlStreamTextReader.cs`.
- `src/System.Text.Xml/Dtd/`: `DtdModel.cs`, `InternalSubsetReader.cs`, `InternalSubsetReader.Attributes.cs`, `InternalSubsetReader.Elements.cs`, `InternalSubsetReader.Entities.cs`, `InternalSubsetReader.Markup.cs`, and `InternalSubsetReader.Notations.cs`.
- `src/System.Text.Xml/Internal/Writer/`: `CoreUtf8XmlWriter.cs`, `CoreUtf8XmlWriter.Content.cs`, and `CoreUtf8XmlWriter.Namespaces.cs`.

## MIT License Notice (.NET Foundation Adaptations)

Portions of the encoding-alias lookup and naming-policy algorithms are adapted from `dotnet/runtime` under the MIT License (`Copyright (c) .NET Foundation and Contributors`). The full license text is retained verbatim in both:

- `src/System.Text.Xml/Internal/Reader/DOTNET-LICENSE.txt`
- `src/System.Text.Xml/DOTNET-LICENSE.txt` (packed at the root of `System.Text.Xml.nupkg`)

Pinned upstream source references (`dotnet/runtime` tag `v10.0.8`, commit `b82454cad0aaaae3db2cf18fbf2cccc36e201ccc`):

- `src/libraries/System.Private.CoreLib/src/System/Text/EncodingData.cs` (lines 20–61) — encoding alias / code-page identity table referenced by `XmlStreamTextReader.cs`.
- `System.Text.Json` `JsonCamelCaseNamingPolicy` and `JsonSeparatorNamingPolicy` — naming-policy algorithms adapted by `XmlNamingPolicy` under the same MIT notice.

## Specification Attribution

Character, name, declaration, namespace, and line-ending intervals in `src/System.Text.Xml/Text/XmlNameCharacters.cs` and the owned reader/DTD files are implemented directly from the W3C specifications:

- [XML 1.0 Fifth Edition](https://www.w3.org/TR/2008/REC-xml-20081126/) (26 November 2008) — `Char`, `S`, `NameStartChar`/`NameChar`, `VersionNum`, `EncName`, declarations, and DTD productions.
- [XML 1.1 Second Edition](https://www.w3.org/TR/2006/REC-xml11-20060816/) — `RestrictedChar`, XML 1.1 name intervals, and line-ending normalization.
- [Namespaces in XML 1.0 Third Edition](https://www.w3.org/TR/2009/REC-xml-names-20091208/) — `NCName`, QName scoping, and §7 conformance constraints.

No W3C XML Conformance Test Suite corpus files are vendored in this repository. Historical development and review notes remain in Git history.
