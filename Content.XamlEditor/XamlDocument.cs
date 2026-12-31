#if DEBUG || TOOLS
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Metadata;
using Robust.Client.UserInterface;

namespace Content.Client.Debugging.XamlEditor;

/// <summary>One source file. Keep comments, namespace declarations and existing whitespace when editing.</summary>
internal sealed class XamlDocument
{
    private readonly string _path;
    private byte[] _original;
    private readonly UTF8Encoding _encoding;
    private readonly string _newline;
    public XDocument Document { get; set; }
    public string ResourceName { get; }

    public XamlDocument(string root, string relativePath)
    {
        if (Path.IsPathRooted(relativePath) || !relativePath.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a relative .xaml path.");

        ResourceName = "Content.Client." + relativePath.Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.');
        _path = root;
        foreach (var part in relativePath.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }))
        {
            if (part is "" or "." or ".." || Path.IsPathRooted(part) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Invalid path component.");

            _path = Path.Combine(_path, part);
            if (File.GetAttributes(_path).HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Linked paths cannot be edited.");
        }

        _original = File.ReadAllBytes(_path);
        _encoding = new UTF8Encoding(_original.AsSpan().StartsWith(Encoding.UTF8.Preamble), true);
        var text = _encoding.GetString(_original.AsSpan(_encoding.Preamble.Length));
        _newline = text.Contains("\r\n") ? "\r\n" : "\n";
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        Document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        if (!typeof(Control).IsAssignableFrom(ResolveDeclaredType(Document.Root!.Name)))
            throw new InvalidDataException("Expected a Robust UI control as the XAML root.");
        XamlTagFormat.Capture(Document, text);
    }

    private static readonly XNamespace UiNamespace = "https://spacestation14.io";

    // A valid control may use the default UI namespace, a prefix or a CLR namespace.
    internal static Type? ResolveDeclaredType(XName name)
    {
        if (name.LocalName.Contains('.'))
            return null;

        var ns = name.NamespaceName;
        var client = typeof(Control).Assembly;
        foreach (var mapping in client.GetCustomAttributes<XmlnsDefinitionAttribute>())
        {
            if (mapping.XmlNamespace == ns && client.GetType($"{mapping.ClrNamespace}.{name.LocalName}") is { } type)
                return type;
        }

        if (!ns.StartsWith("clr-namespace:", StringComparison.Ordinal) && !ns.StartsWith("using:", StringComparison.Ordinal))
            return null;

        var parts = ns[(ns.IndexOf(':') + 1)..].Split(";assembly=", 2);
        var assemblyName = parts.Length == 2 ? parts[1] : "Content.Client";
        var assembly = assemblyName == "Content.Client" ? Assembly.Load(assemblyName) :
            AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == assemblyName);
        return assembly?.GetType($"{parts[0]}.{name.LocalName}");
    }

    public XDocument CopyForEdit()
    {
        var copy = new XDocument(Document);
        foreach (var (original, clone) in Document.Descendants().Zip(copy.Descendants()))
        {
            if (original.Annotation<XamlTagFormat>() is { } format)
                clone.AddAnnotation(format);
        }
        return copy;
    }

    public static XElement AddChild(XElement parent, string type)
    {
        var child = new XElement(UiNamespace + type);
        if (type is "Label" or "Button")
            child.SetAttributeValue("Text", type);

        return AppendChild(parent, child);
    }

    public static bool CanReparent(XElement node, XElement parent) =>
        node.Parent != null && node.Parent != parent && node.Document == parent.Document &&
        !parent.AncestorsAndSelf().Contains(node);

    public static XElement Reparent(XElement node, XElement parent)
    {
        if (!CanReparent(node, parent))
            throw new InvalidOperationException("Choose a different parent outside the selected subtree.");

        // Preserve scoped prefixes, including those used only inside markup extensions.
        foreach (var declaration in node.Ancestors().Attributes().Where(a => a.IsNamespaceDeclaration).DistinctBy(a => a.Name))
        {
            var prefix = declaration.Name.LocalName;
            if (node.Attribute(declaration.Name) != null ||
                (prefix == "xmlns" ? parent.GetDefaultNamespace() : parent.GetNamespaceOfPrefix(prefix)) == declaration.Value)
                continue;
            node.Add(new XAttribute(declaration));
        }

        var oldIndent = Indent(node);
        Delete(node);
        AppendChild(parent, node);
        var newIndent = Indent(node);
        foreach (var space in node.DescendantNodes().OfType<XText>())
        {
            if (space is XCData || !string.IsNullOrWhiteSpace(space.Value) || !space.Value.Contains('\n'))
                continue;
            var start = space.Value.LastIndexOf('\n') + 1;
            if (space.Value[start..].StartsWith(oldIndent, StringComparison.Ordinal))
                space.Value = space.Value[..start] + newIndent + space.Value[(start + oldIndent.Length)..];
        }
        return node;
    }

    private static XElement AppendChild(XElement parent, XElement child)
    {
        var indent = Indent(parent);
        var childIndent = parent.Elements().FirstOrDefault() is { } first ? Indent(first) : indent + "    ";
        if (parent.LastNode is XText tail && string.IsNullOrWhiteSpace(tail.Value))
            tail.AddBeforeSelf("\n" + childIndent, child);
        else
            parent.Add("\n" + childIndent, child, "\n" + indent);
        return child;
    }

    private static string Indent(XElement node)
    {
        if (node.PreviousNode is XText space && string.IsNullOrWhiteSpace(space.Value))
            return space.Value[(space.Value.LastIndexOf('\n') + 1)..];
        return "";
    }

    public static XElement Delete(XElement node)
    {
        var parent = node.Parent ?? throw new InvalidOperationException("Cannot remove the root.");
        if (node.PreviousNode is XText space && string.IsNullOrWhiteSpace(space.Value))
            space.Remove();
        node.Remove();
        return parent;
    }

    public static XElement Move(XElement node, bool up)
    {
        var other = up ? node.ElementsBeforeSelf().LastOrDefault() : node.ElementsAfterSelf().FirstOrDefault();
        if (other == null)
            return node;

        // Swap only the elements, leaving indentation and intervening comments in place.
        var marker = new XComment("");
        node.ReplaceWith(marker);
        other.ReplaceWith(node);
        marker.ReplaceWith(other);
        return node;
    }

    public string GetSourceText()
    {
        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = _encoding,
            NewLineChars = _newline,
            OmitXmlDeclaration = Document.Declaration == null,
        };
        using (var writer = XmlWriter.Create(buffer, settings))
            Document.Save(writer);

        var xml = _encoding.GetString(buffer.ToArray().AsSpan(_encoding.Preamble.Length));
        return XamlTagFormat.Restore(Document, xml);
    }

    public void Save()
    {
        byte[] bytes = [.. _encoding.Preamble, .. _encoding.GetBytes(GetSourceText())];
        var temporary = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            if (!File.ReadAllBytes(_path).AsSpan().SequenceEqual(_original))
                throw new IOException("File changed on disk. Reopen it before saving.");
            File.Move(temporary, _path, true);
            _original = bytes;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
#endif
