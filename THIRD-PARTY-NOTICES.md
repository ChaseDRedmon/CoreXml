# Third-Party Notices

`System.Text.Xml` is licensed under the MIT License (see [LICENSE](LICENSE)).

This repository incorporates or references material governed by the following third-party notices:

## .NET Foundation / dotnet/runtime
Portions of XML character tables, scalar handling, and CoreWCF interop test patterns carry the MIT License of the .NET Foundation:
- See [src/System.Text.Xml/DOTNET-LICENSE.txt](src/System.Text.Xml/DOTNET-LICENSE.txt) and [src/System.Text.Xml/Internal/Reader/DOTNET-LICENSE.txt](src/System.Text.Xml/Internal/Reader/DOTNET-LICENSE.txt).

## CoreWCF
`System.Text.Xml.CoreWCF` and `tests/System.Text.Xml.CoreWCF.Tests` integrate with [CoreWCF](https://github.com/CoreWCF/CoreWCF) (MIT License) through public extension points.

## W3C XML Conformance Test Suite (Not Redistributed)
The W3C XML Conformance Test Suite (`xmlconf-20130923`) contains contributor notices with collection-specific redistribution restrictions (including James Clark's `xmltest`). Accordingly, the W3C archive is **not** vendored or redistributed in this repository or its NuGet packages; CI downloads the pinned archive directly from `w3.org` into ephemeral runner storage and discards it after test execution.
