using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Text;

namespace Common;

public static class HtmlConverter
{
    public static string ToHtmlString(
        this IRichTextNode richText)
    {
        var visitor = VisitationMap.CreateVisitor();
        visitor.AddOutput();
        visitor.Data.Add(FollowedBySeparatorKey, new());
        visitor.Data.AddSiblingTracking();

        var output = visitor.GetOutput();
        // output.Append("<p>");
        visitor.Visit(richText);
        // output.Append("</p>");
        return output.ToString();
    }

    private sealed class FollowedBySeparatorOutput
    {
        public bool? Result;
    }
    private static Key<FollowedBySeparatorOutput> FollowedBySeparatorKey => new(new(nameof(FollowedBySeparatorOutput)));

    private static void SetFollowedBySep(RichTextVisitor v, bool val)
    {
        var c = v.Data.Get(FollowedBySeparatorKey);
        Debug.Assert(c.Result == null);
        c.Result = val;

        v.Data.Action = VisitationAction.Stop;
    }
    private static readonly SearchValues<char> Separators = SearchValues.Create(".,;:\n\r!");
    private static readonly RichTextVisitationMap CheckFollowedBySeparatorVisitationMap = RichTextVisitorDefaults.CreateBuilder()
            .Override<Href>(next => (node, c) =>
            {
                SetFollowedBySep(c, false);
                _ = next;
            })
            .Override<PlainText>(next => (node, c) =>
            {
                var t = node.Text;
                Debug.Assert(t.Length > 0);
                bool isSep = Separators.Contains(t[0]);
                SetFollowedBySep(c, isSep);
                _ = next;
            })
            .Override<MultilineCodeBlock>(next => (node, c) =>
            {
                SetFollowedBySep(c, true);
                _ = next;
                _ = node;
            })
            // .OnUnhandled((a, b) =>
            // {
            //     _ = a;
            //     _ = b;
            // })
            .Build()
        ;

    private static readonly RichTextVisitationMap VisitationMap = RichTextVisitorDefaults.CreateBuilder()
        .AddSiblingTracking()
        .Override<Href>(next => (node, c) =>
        {
            var sb = c.GetOutput();
            var str = node.Url.ToString();
            sb.Append($"""<a href="{new HtmlUnescapedString(str)}">""");
            next(node, c);
            sb.Append("</a>");
        })
        .Override<StyledText>(next => (node, c) =>
        {
            var sb = c.GetOutput();

            var tags = new(StyleFlags Flag, string Tag)[]
            {
                (Flag: StyleFlags.Bold, "b"),
                // Might fail, consider verb||
                (Flag: StyleFlags.Italic, "i"),
                (Flag: StyleFlags.Code, "code"),
                (Flag: StyleFlags.Formula, "code"),
                // TODO: <p style="text-transform: uppercase;">
                (Flag: StyleFlags.Caps, "b"),
            };

            InsertBegin();
            sb.Append($"{new HtmlUnescapedString(node.Text)}");
            InsertEnd();
            next(node, c);
            return;

            void InsertBegin()
            {
                foreach (var x in tags)
                {
                    if (node.Style.HasFlag(x.Flag))
                    {
                        sb.Append($"<{x.Tag}>");
                    }
                }
                if (node.Style != default)
                {
                    sb.Append(' ');
                }
            }
            void InsertEnd()
            {
                if (c.Data.GetSibling() is { } sibling)
                {
                    var sepVisitor = CheckFollowedBySeparatorVisitationMap.CreateVisitor(c.Data);
                    var followed = c.Data.Get(FollowedBySeparatorKey);
                    followed.Result = null;
                    sepVisitor.Visit(sibling);
                    if (followed.Result is false)
                    {
                        sb.Append(' ');
                    }
                    // Restore previous action
                    c.Data.Action = VisitationAction.Recurse;
                }

                foreach (var x in tags.Reverse())
                {
                    if (node.Style.HasFlag(x.Flag))
                    {
                        sb.Append($"</{x.Tag}>");
                    }
                }
            }
        })
        .Override<PlainText>(next => (node, c) =>
        {
            var sb = c.GetOutput();
            sb.Append($"{new HtmlUnescapedString(node.Text)}");
            next(node, c);
        })
        .Override<MultilineCodeBlock>(next => (node, c) =>
        {
            var sb = c.GetOutput();
            sb.AppendLine("<pre>");
            sb.AppendLine($"{new HtmlUnescapedString(node.Code)}");
            sb.AppendLine("</pre>");
            next(node, c);
        })
        .Default<RichText>()
        .Build();
}

// Reserving for a possible impl where a string is not allocated.
public readonly record struct HtmlUnescapedString : ISpanFormattable
{
    private readonly string _i;
    public HtmlUnescapedString(string value)
    {
        const char nonBreakingSpace = '\u00A0';
        var x = value.Replace(' ', nonBreakingSpace);
        _i = WebUtility.HtmlEncode(x);
    }

    public override string ToString() => $"{this}";
    public string ToString(string? format, IFormatProvider? formatProvider) => $"{this}";

    public bool TryFormat(
        Span<char> destination,
        out int charsWritten,
        ReadOnlySpan<char> format,
        IFormatProvider? provider)
    {
        if (_i.TryCopyTo(destination))
        {
            charsWritten = _i.Length;
            return true;
        }
        charsWritten = 0;
        return false;
    }
}
