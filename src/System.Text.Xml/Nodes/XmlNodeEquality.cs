using System.Text;
using System.Text.Xml.Dom;

namespace System.Text.Xml.Nodes;

/// <summary>Iterative structural XML equality across editable <see cref="XmlNode"/> trees and read-only <see cref="XmlElementView"/> subtrees.</summary>
internal static class XmlNodeEquality
{
    internal static bool DeepEquals(XmlNode? left, XmlNode? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;

        var stack = new Stack<(XmlNode Left, XmlNode Right)>(16);
        stack.Push((left, right));

        while (stack.Count > 0)
        {
            (XmlNode l, XmlNode r) = stack.Pop();
            if (ReferenceEquals(l, r))
                continue;

            switch (l)
            {
                case XmlElementNode le when r is XmlElementNode re:
                    if (!string.Equals(le.LocalName, re.LocalName, StringComparison.Ordinal) ||
                        !string.Equals(le.NamespaceUri, re.NamespaceUri, StringComparison.Ordinal))
                        return false;
                    if (!AttributesEqual(le, re))
                        return false;
                    if (!PushCoalescedChildren(le, re, stack))
                        return false;
                    break;

                case XmlTextNode lt when r is XmlTextNode rt:
                    if (!string.Equals(lt.Value, rt.Value, StringComparison.Ordinal))
                        return false;
                    break;

                case XmlCDataNode lc when r is XmlCDataNode rc:
                    if (!string.Equals(lc.Value, rc.Value, StringComparison.Ordinal))
                        return false;
                    break;

                case XmlCommentNode lcm when r is XmlCommentNode rcm:
                    if (!string.Equals(lcm.Value, rcm.Value, StringComparison.Ordinal))
                        return false;
                    break;

                case XmlProcessingInstructionNode lpi when r is XmlProcessingInstructionNode rpi:
                    if (!string.Equals(lpi.Target, rpi.Target, StringComparison.Ordinal) ||
                        !string.Equals(lpi.Data, rpi.Data, StringComparison.Ordinal))
                        return false;
                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    internal static bool DeepEquals(XmlElementView left, XmlElementView right)
    {
        if (left.Equals(right))
            return true;

        var stack = new Stack<(XmlElementView Left, XmlElementView Right)>(16);
        stack.Push((left, right));

        while (stack.Count > 0)
        {
            (XmlElementView le, XmlElementView re) = stack.Pop();
            if (le.Equals(re))
                continue;

            if (!string.Equals(le.LocalName, re.LocalName, StringComparison.Ordinal) ||
                !string.Equals(le.NamespaceUri, re.NamespaceUri, StringComparison.Ordinal))
                return false;

            if (!ViewAttributesEqual(le, re))
                return false;

            List<ViewChild> lChildren = CollectViewChildren(le);
            List<ViewChild> rChildren = CollectViewChildren(re);
            if (lChildren.Count != rChildren.Count)
                return false;

            for (int i = lChildren.Count - 1; i >= 0; i--)
            {
                ViewChild lc = lChildren[i];
                ViewChild rc = rChildren[i];
                if (lc.Kind != rc.Kind)
                    return false;

                switch (lc.Kind)
                {
                    case XmlDomNodeKind.Element:
                        stack.Push((lc.Element, rc.Element));
                        break;
                    case XmlDomNodeKind.ProcessingInstruction:
                        if (!string.Equals(lc.Target, rc.Target, StringComparison.Ordinal) ||
                            !string.Equals(lc.Text, rc.Text, StringComparison.Ordinal))
                            return false;
                        break;
                    default:
                        if (!string.Equals(lc.Text, rc.Text, StringComparison.Ordinal))
                            return false;
                        break;
                }
            }
        }

        return true;
    }

    internal static bool DeepEquals(XmlElementView view, XmlElementNode? node)
    {
        if (node is null)
            return false;

        var stack = new Stack<(XmlElementView View, XmlElementNode Node)>(16);
        stack.Push((view, node));

        while (stack.Count > 0)
        {
            (XmlElementView ve, XmlElementNode ne) = stack.Pop();
            if (!string.Equals(ve.LocalName, ne.LocalName, StringComparison.Ordinal) ||
                !string.Equals(ve.NamespaceUri, ne.NamespaceUri, StringComparison.Ordinal))
                return false;

            if (!ViewAndNodeAttributesEqual(ve, ne))
                return false;

            List<ViewChild> vChildren = CollectViewChildren(ve);
            List<NodeChild> nChildren = CollectNodeChildren(ne);
            if (vChildren.Count != nChildren.Count)
                return false;

            for (int i = vChildren.Count - 1; i >= 0; i--)
            {
                ViewChild vc = vChildren[i];
                NodeChild nc = nChildren[i];
                if (vc.Kind != nc.Kind)
                    return false;

                switch (vc.Kind)
                {
                    case XmlDomNodeKind.Element:
                        stack.Push((vc.Element, nc.Element!));
                        break;
                    case XmlDomNodeKind.ProcessingInstruction:
                        if (!string.Equals(vc.Target, nc.Target, StringComparison.Ordinal) ||
                            !string.Equals(vc.Text, nc.Text, StringComparison.Ordinal))
                            return false;
                        break;
                    default:
                        if (!string.Equals(vc.Text, nc.Text, StringComparison.Ordinal))
                            return false;
                        break;
                }
            }
        }

        return true;
    }

    private static bool AttributesEqual(XmlElementNode left, XmlElementNode right)
    {
        IReadOnlyList<XmlAttributeNode> la = left.Attributes;
        IReadOnlyList<XmlAttributeNode> ra = right.Attributes;
        if (la.Count != ra.Count)
            return false;
        for (int i = 0; i < la.Count; i++)
        {
            XmlAttributeNode attr = la[i];
            if (!right.TryGetAttribute(attr.LocalName, out string? rVal, attr.NamespaceUri) ||
                !string.Equals(attr.Value, rVal, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static bool ViewAttributesEqual(XmlElementView left, XmlElementView right)
    {
        if (left.HasAttributes != right.HasAttributes)
            return false;
        if (!left.HasAttributes)
            return true;

        int leftCount = 0;
        foreach (XmlAttributeView la in left.EnumerateAttributes())
        {
            leftCount++;
            if (!right.TryGetAttribute(la.LocalName, out string? rVal, la.NamespaceUri) ||
                !string.Equals(la.Value, rVal, StringComparison.Ordinal))
                return false;
        }

        int rightCount = 0;
        foreach (XmlAttributeView _ in right.EnumerateAttributes())
            rightCount++;

        return leftCount == rightCount;
    }

    private static bool ViewAndNodeAttributesEqual(XmlElementView view, XmlElementNode node)
    {
        IReadOnlyList<XmlAttributeNode> nodeAttrs = node.Attributes;
        if (!view.HasAttributes)
            return nodeAttrs.Count == 0;

        int viewCount = 0;
        foreach (XmlAttributeView va in view.EnumerateAttributes())
        {
            viewCount++;
            if (!node.TryGetAttribute(va.LocalName, out string? nVal, va.NamespaceUri) ||
                !string.Equals(va.Value, nVal, StringComparison.Ordinal))
                return false;
        }

        return viewCount == nodeAttrs.Count;
    }

    private static bool PushCoalescedChildren(XmlElementNode left, XmlElementNode right, Stack<(XmlNode Left, XmlNode Right)> stack)
    {
        List<NodeChild> lList = CollectNodeChildren(left);
        List<NodeChild> rList = CollectNodeChildren(right);
        if (lList.Count != rList.Count)
            return false;

        for (int i = lList.Count - 1; i >= 0; i--)
        {
            NodeChild lc = lList[i];
            NodeChild rc = rList[i];
            if (lc.Kind != rc.Kind)
                return false;

            switch (lc.Kind)
            {
                case XmlDomNodeKind.Element:
                    stack.Push((lc.Element!, rc.Element!));
                    break;
                case XmlDomNodeKind.ProcessingInstruction:
                    if (!string.Equals(lc.Target, rc.Target, StringComparison.Ordinal) ||
                        !string.Equals(lc.Text, rc.Text, StringComparison.Ordinal))
                        return false;
                    break;
                default:
                    if (!string.Equals(lc.Text, rc.Text, StringComparison.Ordinal))
                        return false;
                    break;
            }
        }
        return true;
    }

    private static List<NodeChild> CollectNodeChildren(XmlElementNode elem)
    {
        int count = elem.ChildCount;
        var list = new List<NodeChild>(count);
        string? pendingText = null;
        StringBuilder? pendingBuilder = null;

        for (int i = 0; i < count; i++)
        {
            XmlNode child = elem.GetChildAt(i);
            if (child is XmlTextNode text)
            {
                if (text.Value.Length == 0)
                    continue;
                AppendText(text.Value, ref pendingText, ref pendingBuilder);
                continue;
            }

            FlushNodeText(list, ref pendingText, ref pendingBuilder);
            switch (child)
            {
                case XmlElementNode el:
                    list.Add(new NodeChild(XmlDomNodeKind.Element, el, null, null));
                    break;
                case XmlCDataNode cdata:
                    list.Add(new NodeChild(XmlDomNodeKind.CData, null, null, cdata.Value));
                    break;
                case XmlCommentNode comment:
                    list.Add(new NodeChild(XmlDomNodeKind.Comment, null, null, comment.Value));
                    break;
                case XmlProcessingInstructionNode pi:
                    list.Add(new NodeChild(XmlDomNodeKind.ProcessingInstruction, null, pi.Target, pi.Data));
                    break;
            }
        }

        FlushNodeText(list, ref pendingText, ref pendingBuilder);
        return list;
    }

    private static List<ViewChild> CollectViewChildren(XmlElementView elem)
    {
        var list = new List<ViewChild>(4);
        string? pendingText = null;
        StringBuilder? pendingBuilder = null;

        foreach (XmlNodeView child in elem.EnumerateNodes())
        {
            XmlDomNodeKind kind = child.Kind;
            if (kind is XmlDomNodeKind.Text or XmlDomNodeKind.Whitespace)
            {
                string val = child.Value;
                if (val.Length == 0)
                    continue;
                AppendText(val, ref pendingText, ref pendingBuilder);
                continue;
            }

            FlushViewText(list, ref pendingText, ref pendingBuilder);
            switch (kind)
            {
                case XmlDomNodeKind.Element:
                    list.Add(new ViewChild(XmlDomNodeKind.Element, child.AsElement(), null, null));
                    break;
                case XmlDomNodeKind.CData:
                    list.Add(new ViewChild(XmlDomNodeKind.CData, default, null, child.Value));
                    break;
                case XmlDomNodeKind.Comment:
                    list.Add(new ViewChild(XmlDomNodeKind.Comment, default, null, child.Value));
                    break;
                case XmlDomNodeKind.ProcessingInstruction:
                    list.Add(new ViewChild(XmlDomNodeKind.ProcessingInstruction, default, child.Target, child.Value));
                    break;
            }
        }

        FlushViewText(list, ref pendingText, ref pendingBuilder);
        return list;
    }

    private static void AppendText(string value, ref string? first, ref StringBuilder? sb)
    {
        if (sb is not null)
        {
            sb.Append(value);
        }
        else if (first is null)
        {
            first = value;
        }
        else
        {
            sb = new StringBuilder(first.Length + value.Length);
            sb.Append(first).Append(value);
        }
    }

    private static void FlushNodeText(List<NodeChild> list, ref string? first, ref StringBuilder? sb)
    {
        if (sb is not null)
        {
            list.Add(new NodeChild(XmlDomNodeKind.Text, null, null, sb.ToString()));
            sb = null;
            first = null;
        }
        else if (first is not null)
        {
            list.Add(new NodeChild(XmlDomNodeKind.Text, null, null, first));
            first = null;
        }
    }

    private static void FlushViewText(List<ViewChild> list, ref string? first, ref StringBuilder? sb)
    {
        if (sb is not null)
        {
            list.Add(new ViewChild(XmlDomNodeKind.Text, default, null, sb.ToString()));
            sb = null;
            first = null;
        }
        else if (first is not null)
        {
            list.Add(new ViewChild(XmlDomNodeKind.Text, default, null, first));
            first = null;
        }
    }

    private readonly struct NodeChild(XmlDomNodeKind kind, XmlElementNode? element, string? target, string? text)
    {
        public readonly XmlDomNodeKind Kind = kind;
        public readonly XmlElementNode? Element = element;
        public readonly string? Target = target;
        public readonly string? Text = text;
    }

    private readonly struct ViewChild(XmlDomNodeKind kind, XmlElementView element, string? target, string? text)
    {
        public readonly XmlDomNodeKind Kind = kind;
        public readonly XmlElementView Element = element;
        public readonly string? Target = target;
        public readonly string? Text = text;
    }
}
