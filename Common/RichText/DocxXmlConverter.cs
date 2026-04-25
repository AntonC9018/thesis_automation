using System.Text;
using System.Xml;

namespace Common;

public readonly record struct DocxConverterOptions()
{
    public bool WrapInParagraph { get; init; } = false;
    public string? InlineCodeStyleId { get; init; } = "InlineCodeChar";
    public string? CodeBlockStyleId { get; init; } = "CodeBlock";
}

// claude wrote this
public static class DocxConverter
{
    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    // Helpers for writing w:-prefixed XML without repeating the prefix/ns everywhere
    extension(XmlWriter w)
    {
        private void WStartElement(string localName)
            => w.WriteStartElement("w", localName, WordNs);

        private void WAttributeString(string localName, string? value)
            => w.WriteAttributeString("w", localName, WordNs, value);

        private void WElementString(string localName, string? value = null)
            => w.WriteElementString("w", localName, WordNs, value);
    }

    private static readonly Key<string> CodeStyleIdKey = new(new("CodeStyleId"));

    extension (IRichTextNode richText)
    {
        public void ToDocxRunsXml(StringBuilder sb, DocxConverterOptions opts)
        {
            var settings = new XmlWriterSettings
            {
                OmitXmlDeclaration = true,
                Indent = false,
                ConformanceLevel = ConformanceLevel.Fragment,
            };

            var visitor = VisitationMap.CreateVisitor();
            visitor.Data.Add(CodeStyleIdKey!, opts.InlineCodeStyleId);

            using (var xmlWriter = XmlWriter.Create(sb, settings))
            {
                visitor.Data.Add(WriterKey, xmlWriter);

                if (opts.WrapInParagraph)
                {
                    xmlWriter.WStartElement("p");
                }

                visitor.Visit(richText);

                if (opts.WrapInParagraph)
                {
                    xmlWriter.WriteEndElement(); // w:p
                }

                xmlWriter.Flush();
            }
        }

        public string ToDocxRunsXml(DocxConverterOptions opts)
        {
            var sb = new StringBuilder();
            richText.ToDocxRunsXml(sb, opts);
            return sb.ToString();
        }
    }

    private static readonly Key<XmlWriter> WriterKey = new(new("XmlWriter"));

    private static XmlWriter GetWriter(this RichTextVisitor visitor)
        => visitor.Data.Get(WriterKey);

    private static void WriteRStyle(XmlWriter w, string val)
    {
        w.WStartElement("rStyle");
        w.WAttributeString("val", val);
        w.WriteEndElement();
    }

    private static void WriteRPr(
        XmlWriter w,
        StyleFlags style,
        string? codeStyleId)
    {
        if (style == 0) return;

        w.WStartElement("rPr");

        if (style.HasFlag(StyleFlags.Bold) && style.HasFlag(StyleFlags.Italic))
        {
            w.WElementString("b");
            w.WElementString("i");
            w.WElementString("iCs");
        }
        else if (style.HasFlag(StyleFlags.Bold))
        {
            w.WElementString("b");
        }
        else if (style.HasFlag(StyleFlags.Italic))
        {
            w.WElementString("i");
            w.WElementString("iCs");
        }
        if (style.HasFlag(StyleFlags.Code)
            && codeStyleId != null)
        {
            WriteRStyle(w, codeStyleId);
        }

        w.WriteEndElement(); // w:rPr
    }

    private static void WriteRun(RichTextVisitor c, string text, StyleFlags style = 0)
    {
        var w = c.GetWriter();
        w.WStartElement("r");
        WriteRPr(w, style, c.Data.Get(CodeStyleIdKey));
        w.WStartElement("t");
        w.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
        w.WriteString(text);
        w.WriteEndElement(); // w:t
        w.WriteEndElement(); // w:r
    }

    private static readonly RichTextVisitationMap VisitationMap =
        RichTextVisitorDefaults.CreateBuilder()
            .Override<PlainText>(next => (node, c) =>
            {
                WriteRun(c, node.Text);
                next(node, c);
            })
            .Override<StyledText>(next => (node, c) =>
            {
                WriteRun(c, node.Text, node.Style);
                next(node, c);
            })
            // Href: recurse into children, rendering link text and ignoring URL
            .Default<Href>()
            .Default<RichText>()
            .Build();
}
