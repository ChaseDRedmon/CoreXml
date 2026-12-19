using System.Collections.Frozen;

namespace System.Text.Xml.Svg.Sanitizer;

internal static class SvgDefaultAllowlists
{
    internal const string SvgNamespaceUri = "http://www.w3.org/2000/svg";
    internal const string XLinkNamespaceUri = "http://www.w3.org/1999/xlink";
    internal const string XmlNamespaceUri = "http://www.w3.org/XML/1998/namespace";

    internal static readonly byte[] SvgNamespaceUtf8 = "http://www.w3.org/2000/svg"u8.ToArray();
    internal static readonly byte[] XLinkNamespaceUtf8 = "http://www.w3.org/1999/xlink"u8.ToArray();
    internal static readonly byte[] XmlNamespaceUtf8 = "http://www.w3.org/XML/1998/namespace"u8.ToArray();

    // Strict SVG 1.1 (2e) & SVG 2 graphical element allowlist.
    // Explicitly excludes script, foreignObject, SMIL animation elements (animate, animateTransform,
    // animateColor, animateMotion, set, discard, mpath), handler, listener, HTML/media elements, and font/glyph defs.
    internal static readonly FrozenSet<string> Elements = new[]
    {
        // Structure & containers
        "svg", "g", "defs", "symbol", "use", "title", "desc", "switch", "a",
        // Shapes
        "circle", "ellipse", "line", "path", "polygon", "polyline", "rect",
        // Text
        "text", "tspan", "textPath",
        // Gradients & paint servers
        "linearGradient", "radialGradient", "stop", "pattern", "solidcolor",
        // Clipping, masking, markers, images, views
        "clipPath", "mask", "marker", "image", "view",
        // Style (further gated by AllowStyleElement and CSS sanitizer)
        "style",
        // Filter primitives
        "filter", "feBlend", "feColorMatrix", "feComponentTransfer", "feComposite",
        "feConvolveMatrix", "feDiffuseLighting", "feDisplacementMap", "feDistantLight",
        "feDropShadow", "feFlood", "feFuncA", "feFuncB", "feFuncG", "feFuncR",
        "feGaussianBlur", "feImage", "feMerge", "feMergeNode", "feMorphology",
        "feOffset", "fePointLight", "feSpecularLighting", "feSpotLight", "feTile",
        "feTurbulence",
    }.ToFrozenSet(StringComparer.Ordinal);

    // Strict unprefixed SVG 1.1 (2e) & SVG 2 attribute allowlist (case-sensitive).
    // Explicitly excludes all on* event handlers (also blocked unconditionally), attributeName,
    // formaction, action, src, srcdoc, data, and arbitrary data-* attributes.
    internal static readonly FrozenSet<string> Attributes = new[]
    {
        // Core & accessibility
        "id", "class", "style", "lang", "role",
        "aria-label", "aria-labelledby", "aria-describedby", "aria-hidden",
        // Geometry, layout & viewport
        "version", "baseProfile", "viewBox", "preserveAspectRatio",
        "x", "y", "x1", "y1", "x2", "y2", "cx", "cy", "r", "rx", "ry",
        "width", "height", "dx", "dy", "d", "points", "pathLength",
        "transform", "transform-origin", "transform-box", "rotate",
        "lengthAdjust", "textLength", "startOffset", "method", "spacing", "side",
        "refX", "refY", "markerWidth", "markerHeight", "markerUnits", "orient",
        "patternUnits", "patternContentUnits", "patternTransform",
        "gradientUnits", "gradientTransform", "spreadMethod",
        "fx", "fy", "fr", "offset",
        "clipPathUnits", "maskUnits", "maskContentUnits", "filterUnits", "primitiveUnits",
        "systemLanguage", "requiredFeatures", "requiredExtensions",
        // Paint & presentation
        "fill", "fill-opacity", "fill-rule",
        "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin",
        "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "stroke-opacity",
        "opacity", "color", "color-interpolation", "color-interpolation-filters", "color-rendering",
        "stop-color", "stop-opacity", "flood-color", "flood-opacity",
        "lighting-color", "solid-color", "solid-opacity",
        "paint-order", "vector-effect",
        "clip-path", "clip-rule", "mask", "mask-type", "filter",
        "marker", "marker-start", "marker-mid", "marker-end",
        "display", "visibility", "overflow",
        "shape-rendering", "image-rendering", "text-rendering",
        "pointer-events", "mix-blend-mode", "isolation", "enable-background",
        // Typography
        "font", "font-family", "font-size", "font-size-adjust", "font-stretch",
        "font-style", "font-variant", "font-weight",
        "letter-spacing", "word-spacing", "line-height",
        "text-anchor", "text-decoration", "dominant-baseline", "alignment-baseline",
        "baseline-shift", "direction", "unicode-bidi", "writing-mode", "kerning",
        "white-space",
        // Filter primitive attributes
        "in", "in2", "result", "mode", "type", "values", "tableValues",
        "slope", "intercept", "amplitude", "exponent", "operator",
        "k1", "k2", "k3", "k4", "order", "kernelMatrix", "divisor", "bias",
        "targetX", "targetY", "edgeMode", "kernelUnitLength", "preserveAlpha",
        "surfaceScale", "diffuseConstant", "specularConstant", "specularExponent",
        "scale", "xChannelSelector", "yChannelSelector", "stdDeviation", "radius",
        "azimuth", "elevation", "z", "pointsAtX", "pointsAtY", "pointsAtZ",
        "limitingConeAngle", "baseFrequency", "numOctaves", "seed", "stitchTiles",
        // Links & <style>
        "href", "media", "title",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static readonly FrozenSet<string> XLinkAttributes = new[]
    {
        "href", "title", "role", "arcrole", "show", "type", "actuate",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static readonly FrozenSet<string> XmlAttributes = new[]
    {
        "lang", "space",
    }.ToFrozenSet(StringComparer.Ordinal);

    // Attributes whose values may carry CSS url(...) references (must be fragment-only #id).
    internal static readonly FrozenSet<string> UrlBearingAttributes = new[]
    {
        "fill", "stroke", "clip-path", "mask", "filter",
        "marker", "marker-start", "marker-mid", "marker-end",
    }.ToFrozenSet(StringComparer.Ordinal);

    // Strict CSS property allowlist (ASCII case-insensitive).
    // Explicitly excludes behavior, -moz-binding, -o-link, background(-image), list-style(-image),
    // content, cursor, src, position, z-index, animation, transition.
    internal static readonly FrozenSet<string> CssProperties = new[]
    {
        // Colors & paint
        "fill", "fill-opacity", "fill-rule",
        "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin",
        "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "stroke-opacity",
        "color", "color-interpolation", "color-interpolation-filters", "color-rendering",
        "stop-color", "stop-opacity", "flood-color", "flood-opacity",
        "lighting-color", "solid-color", "solid-opacity",
        "opacity", "paint-order", "vector-effect", "isolation", "mix-blend-mode",
        // Clipping, masking, markers, filters
        "clip-path", "clip-rule", "mask", "mask-type",
        "marker", "marker-start", "marker-mid", "marker-end", "filter",
        // Visibility & rendering
        "display", "visibility", "overflow", "enable-background",
        "shape-rendering", "image-rendering", "text-rendering", "pointer-events",
        // Typography
        "font", "font-family", "font-size", "font-size-adjust", "font-stretch",
        "font-style", "font-variant", "font-weight",
        "letter-spacing", "word-spacing", "line-height",
        "text-anchor", "text-decoration", "dominant-baseline", "alignment-baseline",
        "baseline-shift", "direction", "unicode-bidi", "writing-mode",
        "kerning", "white-space",
        // Safe geometry / transforms
        "transform", "transform-origin", "transform-box",
        "width", "height", "x", "y", "cx", "cy", "r", "rx", "ry", "d",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static readonly FrozenSet<string> SafeRasterDataMimeTypes = new[]
    {
        "image/png", "image/jpeg", "image/jpg", "image/gif", "image/webp", "image/bmp",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Strict allowlist of safe SVG/CSS value functions (ASCII case-insensitive).
    // Fail-closed: rejects expression, image, image-set, cross-fade, -webkit-cross-fade, element,
    // paint, src, env, attr, and split/obfuscated tokens such as "rl(" from "u/*x*/rl(...)".
    internal static readonly FrozenSet<string> AllowedCssFunctions = new[]
    {
        "rgb", "rgba", "hsl", "hsla", "hwb", "lab", "lch", "oklab", "oklch", "color", "color-mix",
        "calc", "min", "max", "clamp", "var",
        "matrix", "matrix3d", "translate", "translatex", "translatey", "translatez", "translate3d",
        "scale", "scalex", "scaley", "scalez", "scale3d",
        "rotate", "rotatex", "rotatey", "rotatez", "rotate3d",
        "skew", "skewx", "skewy", "perspective",
        "blur", "brightness", "contrast", "drop-shadow", "grayscale", "hue-rotate",
        "invert", "opacity", "saturate", "sepia",
        "path", "circle", "ellipse", "inset", "polygon", "rect", "xywh",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // Elements that are explicitly dangerous / disallowed (used for descriptive finding messages).
    internal static readonly FrozenSet<string> ExplicitlyForbiddenElements = new[]
    {
        "script", "foreignObject",
        "animate", "animateTransform", "animateColor", "animateMotion", "set", "discard", "mpath",
        "handler", "listener", "iframe", "embed", "object",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> ElementsLookup =
        Elements.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> AttributesLookup =
        Attributes.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> XLinkAttributesLookup =
        XLinkAttributes.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> XmlAttributesLookup =
        XmlAttributes.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> UrlBearingAttributesLookup =
        UrlBearingAttributes.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> CssPropertiesLookup =
        CssProperties.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> SafeRasterDataMimeTypesLookup =
        SafeRasterDataMimeTypes.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> AllowedCssFunctionsLookup =
        AllowedCssFunctions.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> ExplicitlyForbiddenElementsLookup =
        ExplicitlyForbiddenElements.GetAlternateLookup<ReadOnlySpan<char>>();
}
