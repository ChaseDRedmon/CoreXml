# System.Text.Xml.Linking

Bounded, NativeAOT-compatible (`IsAotCompatible=true`) W3C XLink 1.0/1.1 graph parsing and traversal, XPointer `element()` fragment resolution, `xml:id`/custom ID indexing, and deny-by-default SSRF-safe external link policy over `System.Text.Xml.Dom.XmlDocument` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` only (zero `System.Xml` or reflection dependencies)

## Features

- **W3C XLink 1.0/1.1 (`http://www.w3.org/1999/xlink`):** `simple`, `extended`, `locator`, `resource`, `arc`, and `title` links, `show`/`actuate`/`role`/`arcrole`/`from`/`to`, arc override precedence and `use="prohibited"`-style prohibition hooks, bounded DFS traversal with cycle detection and diamond-DAG expansion caps.
- **Bounded Fragment & XPointer Resolution:** O(N) `Dictionary` ID indexing over `System.Text.Xml.Dom.XmlDocument` supporting `xml:id` plus custom namespace-qualified or local ID attributes (e.g., `gml:id`), fail-closed duplicate-ID rejection, `#id` shorthand, and W3C XPointer `element(id/1/2)` / `element(/1/2)` child sequences.
- **Deny-by-default External Link Policy (SSRF Defense):** `DenyAllLinkResolver` default policy and `AllowlistedLinkResolverPolicy` with explicit scheme, host, and CIDR allowlists, default blocking of loopback, RFC 1918 private, IPv6 ULA, link-local (cloud metadata), CGNAT, multicast, and unspecified ranges (including IPv4-mapped IPv6 unmapping), plus bounded redirects, timeouts, and response byte caps.

## Documentation

- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
- [Getting Started](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/GETTING-STARTED.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
