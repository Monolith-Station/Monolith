#if DEBUG || TOOLS
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Content.Client.Debugging.XamlEditor;

/// <summary>
/// PreserveWhitespace doesn't cover the inside of start tags. Keep their spelling on the
/// elements, so moving a subtree also moves its formatting. XmlWriter still handles namespaces,
/// escaping and the rest of the document, including all newly inserted elements.
/// </summary>
internal sealed class XamlTagFormat(string qualifiedName)
{
    private readonly string _name = qualifiedName;
    private sealed record Attribute(string Prefix, string Text, string Value, char Quote);
    private readonly Dictionary<string, Attribute> _attributes = new();
    private string _trailing = "";

    public static void Capture(XDocument document, string source)
    {
        foreach (var (element, _, _, format) in Tags(document, source))
        {
            if (format != null)
                element.AddAnnotation(format);
        }
    }

    public static string Restore(XDocument document, string source)
    {
        var result = new StringBuilder(source.Length);
        var offset = 0;
        foreach (var (element, start, end, format) in Tags(document, source))
        {
            if (element.Annotation<XamlTagFormat>() is not { } original)
                continue;

            // Several files declare multiple prefixes for the same CLR namespace. Keep the
            // original prefix on both tags rather than letting LINQ to XML pick the last one.
            result.Append(source, offset, start - offset).Append(original._name);
            offset = end;
            if (format == null)
                continue;

            foreach (var (name, current) in format._attributes)
            {
                var attr = original._attributes.GetValueOrDefault(name, current);
                var text = attr.Value == current.Value ? attr.Text : current.Text;
                if (attr.Quote == '\'' && attr.Value != current.Value)
                    text = text.Replace("'", "&apos;");
                result.Append(attr.Prefix).Append(text).Append(attr.Quote);
            }
            result.Append(original._trailing);
        }
        return result.Append(source, offset, source.Length - offset).ToString();
    }

    // Let XmlReader identify real tags and attribute boundaries (including quotes in comments,
    // embedded '>' characters and multiline values). End tags only need their names restored.
    private static IEnumerable<(XElement Element, int Start, int End, XamlTagFormat? Format)> Tags(XDocument document, string text)
    {
        using var elements = document.Descendants().GetEnumerator();
        var parents = new Stack<XElement>();
        using var reader = XmlReader.Create(new StringReader(text));
        var position = (IXmlLineInfo) reader;
        var line = 1;
        var lineStart = 0;
        int Offset()
        {
            while (line < position.LineNumber)
            {
                lineStart = text.IndexOfAny(['\r', '\n'], lineStart) + 1;
                if (text[lineStart - 1] == '\r' && lineStart < text.Length && text[lineStart] == '\n')
                    lineStart++;
                line++;
            }
            return lineStart + position.LinePosition - 1;
        }

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                var nameStart = Offset();
                yield return (parents.Pop(), nameStart, nameStart + reader.Name.Length, null);
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element)
                continue;

            if (!elements.MoveNext())
                throw new InvalidDataException("Unexpected element in serialized XAML.");
            if (!reader.IsEmptyElement)
                parents.Push(elements.Current);
            var format = new XamlTagFormat(reader.Name);
            var start = Offset();
            var cursor = start + reader.Name.Length;
            while (reader.MoveToNextAttribute())
            {
                var quote = reader.QuoteChar;
                var value = text.IndexOf(quote, Offset() + reader.Name.Length) + 1;
                var end = text.IndexOf(quote, value);
                format._attributes.Add(reader.Name, new Attribute(text[cursor..value], text[value..end], reader.Value, quote));
                cursor = end + 1;
            }
            reader.MoveToElement();
            var close = text.IndexOf('>', cursor) - (reader.IsEmptyElement ? 1 : 0);
            format._trailing = text[cursor..close];
            yield return (elements.Current, start, close, format);
        }
    }
}
#endif
