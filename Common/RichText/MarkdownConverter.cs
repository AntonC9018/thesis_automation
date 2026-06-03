using System.Buffers;
using System.Text;

namespace Common;

public static class MarkdownConverter
{
    public static string ToMarkdownString(
        this IRichTextNode richText)
    {
        var visitor = VisitationMap.CreateVisitor();
        visitor.AddOutput();
        visitor.Visit(richText);
        return visitor.GetOutput().ToString();
    }

    private static readonly RichTextVisitationMap VisitationMap = RichTextVisitorDefaults.CreateBuilder()
        .Override<Href>(next => (node, c) =>
        {
            var sb = c.GetOutput();
            sb.Append("[");
            next(node, c);
            var str = node.Url.ToString();
            sb.Append($"]({str})");
        })
        .Override<StyledText>(next => (node, c) =>
        {
            var sb = c.GetOutput();

            void InsertChars(bool reverse)
            {
                var chars = new (StyleFlags Flag, string Label)[]
                {
                    (StyleFlags.Bold, "**"),
                    // Might fail, consider verb||
                    (StyleFlags.Italic, "*"),
                    (StyleFlags.Code, "`"),
                    // TODO: $` `$
                    (StyleFlags.Formula, "`"),
                    // TODO:
                    (StyleFlags.Caps, "**"),
                };
                if (reverse)
                {
                    Array.Reverse(chars);
                }
                foreach (var x in chars)
                {
                    if (node.Style.HasFlag(x.Flag))
                    {
                        sb.Append(x.Label);
                    }
                }
            }

            InsertChars(reverse: false);
            // TODO: escape
            AppendEscapedString(sb, node.Text);
            next(node, c);
            InsertChars(reverse: true);
        })
        .Override<PlainText>(next => (node, c) =>
        {
            var sb = c.GetOutput();
            AppendEscapedString(sb, node.Text);
            next(node, c);
        })
        .Override<MultilineCodeBlock>(next => (node, c) =>
        {
            var sb = c.GetOutput();
            sb.AppendLine("```");
            AppendEscapedString(sb, node.Code);
            sb.AppendLine("```");
            next(node, c);
        })
        .Default<RichText>()
        .Build();

    private static readonly SearchValues<char> _escapedChars = SearchValues.Create(@"\`*_{}[]()#+-.!|>");
    private static void AppendEscapedString(StringBuilder sb, ReadOnlySpan<char> str)
    {
        var current = str;
        while (true)
        {
            // if (current.Length == 0)
            // {
            //     break;
            // }

            var until = current.IndexOfAny(_escapedChars);
            if (until == -1)
            {
                sb.Append(current);
                break;
            }

            var part = current[.. until];
            sb.Append(part);

            const char escapeChar = '\\';
            sb.Append(escapeChar);
            sb.Append(current[until]);

            current = current[(until + 1) ..];
        }
    }
}