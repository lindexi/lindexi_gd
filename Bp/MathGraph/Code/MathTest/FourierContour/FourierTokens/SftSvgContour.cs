using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace FourierTokens;

internal static class SftSvgContour
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string PaintAttributes = "id fill fill-opacity fill-rule stroke stroke-width stroke-opacity stroke-linejoin stroke-linecap stroke-miterlimit stroke-dasharray stroke-dashoffset opacity color";
    private static readonly Regex GeometryTag = new(@"</?(?:[\w.-]+:)?(?:svg|circle|ellipse|rect|polygon|path|line|polyline|text|g|use)(?:\s|/?>)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly Regex AnyTag = new(@"<[!?/\p{L}]", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PaintValue = new(@"\A(?:none|[a-zA-Z]+|#[0-9a-fA-F]{3,8}|(?:rgb|rgba|hsl|hsla)\([0-9.%+\-,\s]+\))\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex XmlDeclaration = new(@"\A<\?xml\s+version\s*=\s*(?:""1\.0""|'1\.0')(?:\s+encoding\s*=\s*(?:""utf-8""|'utf-8'))?\s*\?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool HasMarkup(string text) => GeometryTag.IsMatch(text) || text.Contains("&lt;", StringComparison.Ordinal);

    internal static bool TryFit(string reply, CancellationToken cancellationToken, out float[] coefficients,
        out string groupId, out string reason)
    {
        coefficients = [];
        groupId = "";
        reason = "unsafeOrUnsupportedMarkup";
        if (reply.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) || reply.Contains("<!ENTITY", StringComparison.OrdinalIgnoreCase)
            || reply.Contains("&lt;", StringComparison.Ordinal))
            return false;

        var start = AnyTag.Match(reply);
        if (!start.Success)
        {
            reason = "noSvgMarkup";
            return false;
        }
        int end = reply.LastIndexOf('>');
        if (end < start.Index)
        {
            reason = "invalidSvgXml";
            return false;
        }

        XElement wrapper;
        try
        {
            string xml = reply[start.Index..(end + 1)];
            xml = XmlDeclaration.Replace(xml, "", 1);
            using var text = new StringReader("<sft-root>" + xml + "</sft-root>");
            using var reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 256 * 1024,
                IgnoreComments = true
            });
            wrapper = XElement.Load(reader);
        }
        catch (XmlException)
        {
            reason = "invalidSvgXml";
            return false;
        }

        if (!OnlyElementsAndWhitespace(wrapper)) return false;
        var roots = wrapper.Elements().Take(2).ToArray();
        if (roots.Length != 1)
        {
            reason = "multipleOrMissingSvgRoots";
            return false;
        }

        var root = roots[0];
        var svgNs = root.Name.Namespace;
        if (svgNs != XNamespace.None && svgNs.NamespaceName != SvgNamespace) return false;
        var viewport = default(SvgViewport);
        XElement? geometry = null;
        var stack = new Stack<(XElement Element, int Depth)>();
        stack.Push((root, 0));
        while (stack.TryPop(out var next))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (element, depth) = next;
            if (depth > 16 || element.Name.Namespace != svgNs) return false;
            string name = element.Name.LocalName;
            if (depth > 0 && name is "title" or "desc")
            {
                if (element.HasAttributes || element.Nodes().Any(node => node is not XText || node is XCData)) return false;
                continue;
            }
            if (!OnlyElementsAndWhitespace(element)) return false;
            var allowed = name switch
            {
                "svg" when depth == 0 => "width height viewBox preserveAspectRatio version",
                "g" when depth > 0 => "",
                "circle" => "cx cy r",
                "ellipse" => "cx cy rx ry",
                "rect" => "x y width height rx ry",
                "polygon" => "points",
                "path" => "d",
                "line" or "polyline" => null,
                _ => null
            };
            if (allowed is null)
            {
                if (name is "line" or "polyline") reason = "openShape";
                return false;
            }
            if (!SupportedAttributes(element, allowed)) return false;

            if (name == "svg")
            {
                if (!SvgViewport.TryRead(element, out viewport))
                {
                    reason = "unsupportedViewport";
                    return false;
                }
            }
            else if (name != "g")
            {
                if (geometry is not null)
                {
                    reason = "multipleShapes";
                    return false;
                }
                geometry = element;
                if (element.Elements().Any(child => child.Name.LocalName is not ("title" or "desc"))) return false;
            }
            foreach (var child in element.Elements()) stack.Push((child, depth + 1));
        }

        if (geometry is null)
        {
            reason = "missingShape";
            return false;
        }
        if (!HasVisiblePaint(geometry))
        {
            reason = "invisibleShape";
            return false;
        }
        if (!SvgOutline.TryRead(geometry, viewport, cancellationToken, out var points, out reason)) return false;
        return SftContourFourier.TryFit(points, viewport, cancellationToken, out coefficients, out groupId, out reason);
    }

    private static bool OnlyElementsAndWhitespace(XElement element) => element.Nodes().All(node => node is XElement
        || node is XText text && node is not XCData && string.IsNullOrWhiteSpace(text.Value));

    private static bool SupportedAttributes(XElement element, string geometryAttributes)
    {
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration)
            {
                if (attribute.Value != SvgNamespace) return false;
                continue;
            }
            if (attribute.Name.Namespace != XNamespace.None) return false;
            string name = attribute.Name.LocalName;
            string value = attribute.Value.Trim();
            if (ContainsWord(geometryAttributes, name)) continue;
            if (!ContainsWord(PaintAttributes, name)) return false;
            if (name is "fill" or "stroke" or "color")
            {
                if (!PaintValue.IsMatch(value)) return false;
            }
            else if (name is "opacity" or "fill-opacity" or "stroke-opacity")
            {
                if (!SvgNumbers.TryLength(value, out double opacity) || opacity <= 0 || opacity > 1) return false;
            }
            else if (name == "stroke-width")
            {
                if (!SvgNumbers.TryLength(value, out double width) || width < 0) return false;
            }
            else if (name == "stroke-dasharray" && value != "none")
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasVisiblePaint(XElement geometry)
    {
        string? fill = null, stroke = null, strokeWidth = null;
        foreach (var element in geometry.AncestorsAndSelf())
        {
            fill ??= ((string?)element.Attribute("fill"))?.Trim();
            stroke ??= ((string?)element.Attribute("stroke"))?.Trim();
            strokeWidth ??= (string?)element.Attribute("stroke-width");
        }
        return fill is null || !IsInvisible(fill) || (stroke is not null && !IsInvisible(stroke)
            && (strokeWidth is null || SvgNumbers.TryLength(strokeWidth, out double width) && width > 0));

        static bool IsInvisible(string paint) => paint.Equals("none", StringComparison.OrdinalIgnoreCase)
            || paint.Equals("transparent", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsWord(string words, string word) => (" " + words + " ").Contains(" " + word + " ", StringComparison.Ordinal);
}
