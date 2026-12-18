using System.Globalization;
using System.Text;
using System.Xml.Linq;
using MockCohort.Plan;
using MockCohort.Rendering;

namespace MockCohort.Pages;

public enum TextAlignment
{
    Left,
    Center,
}

/// <summary>An A4 page in points, filled from top to bottom.</summary>
public sealed class SvgPage(FontSet _fonts)
{
    public const float Width = 595;
    public const float Height = 842;
    public const float Margin = 62;
    public const float ContentWidth = Width - 2 * Margin;

    private const float LineSpacing = 1.35f;
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    private readonly XElement _root = new(
        Svg + "svg",
        new XAttribute("width", Format(Width)),
        new XAttribute("height", Format(Height)),
        new XAttribute("viewBox", $"0 0 {Format(Width)} {Format(Height)}"));

    /// <summary>The top of the next line.</summary>
    public float Y { get; set; } = Margin;

    public override string ToString()
    {
        return _root.ToString(SaveOptions.DisableFormatting);
    }

    public void Text(
        string text,
        float size = 13,
        bool isBold = false,
        TextAlignment alignment = TextAlignment.Left)
    {
        foreach (var line in Wrap(text, ContentWidth, size, isBold))
        {
            var x = alignment switch
            {
                TextAlignment.Left => Margin,
                TextAlignment.Center => (Width - _fonts.MeasureWidth(line, size, isBold)) / 2,
                _ => throw new ArgumentOutOfRangeException(nameof(alignment)),
            };
            PlaceLine(line, x: x, size, isBold);
        }
    }

    /// <summary>Two columns with borders. Returns nothing readable for an empty value.</summary>
    public void TableRow(string label, string value)
    {
        const float size = 12;
        const float padding = 7;
        const float labelWidth = ContentWidth * 0.5f;

        var top = Y;
        Y = top + padding;
        PlaceLines(label, x: Margin + padding, width: labelWidth - 2 * padding);
        var labelBottom = Y;

        Y = top + padding;
        PlaceLines(value, x: Margin + labelWidth + padding, width: ContentWidth - labelWidth - 2 * padding);
        Y = Math.Max(labelBottom, Y) + padding;

        Rectangle(x: Margin, y: top, width: labelWidth, height: Y - top);
        Rectangle(x: Margin + labelWidth, y: top, width: ContentWidth - labelWidth, height: Y - top);

        void PlaceLines(string text, float x, float width)
        {
            foreach (var line in Wrap(text, width, size, isBold: false))
            {
                PlaceLine(line, x: x, size, isBold: false);
            }
        }
    }

    /// <summary>A label, a line with a scribble on it, and the name of who signed.</summary>
    public void Signature(string label, string name, DeterministicRandom random)
    {
        const float size = 13;
        const float lineStart = Margin + 165;
        const float lineLength = 110;

        var top = Y;
        PlaceLine(label, x: Margin, size, isBold: false);
        var bottom = Y;
        Y = top;
        PlaceLine(name, x: lineStart + lineLength + 12, size, isBold: false);
        Y = bottom;

        var baseline = top + size;
        Path($"M {Format(lineStart)} {Format(baseline + 2)} h {Format(lineLength)}", strokeWidth: 0.7f, "black");
        Scribble(x: lineStart + 12, baseline: baseline, random);
    }

    private void Scribble(float x, float baseline, DeterministicRandom random)
    {
        var path = new StringBuilder($"M {Format(x)} {Format(baseline)}");
        for (int i = 0; i < 7; i++)
        {
            var nextX = x + random.Next(min: 7, max: 13);
            path.Append(CultureInfo.InvariantCulture, $" Q {Format(x + random.Next(min: -4, max: 10))}");
            path.Append(CultureInfo.InvariantCulture, $" {Format(baseline - random.Next(min: 6, max: 17))}");
            path.Append(CultureInfo.InvariantCulture, $" {Format(nextX)}");
            path.Append(CultureInfo.InvariantCulture, $" {Format(baseline - random.Next(min: -2, max: 5))}");
            x = nextX;
        }
        Path(path.ToString(), strokeWidth: 1.1f, stroke: "#1c2f7a");
    }

    private void PlaceLine(string text, float x, float size, bool isBold)
    {
        _root.Add(new XElement(
            Svg + "text",
            new XAttribute("x", Format(x)),
            new XAttribute("y", Format(Y + size)),
            new XAttribute("font-family", FontSet.FamilyName),
            new XAttribute("font-size", Format(size)),
            new XAttribute("font-weight", isBold ? "bold" : "normal"),
            text));
        Y += size * LineSpacing;
    }

    private void Rectangle(float x, float y, float width, float height)
    {
        Path(
            $"M {Format(x)} {Format(y)} h {Format(width)} v {Format(height)} h {Format(-width)} Z",
            strokeWidth: 0.7f,
            stroke: "black");
    }

    private void Path(string data, float strokeWidth, string stroke)
    {
        _root.Add(new XElement(
            Svg + "path",
            new XAttribute("d", data),
            new XAttribute("fill", "none"),
            new XAttribute("stroke", stroke),
            new XAttribute("stroke-width", Format(strokeWidth))));
    }

    private IEnumerable<string> Wrap(string text, float width, float size, bool isBold)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            var longer = line.Length == 0 ? word : $"{line} {word}";
            if (line.Length != 0 && _fonts.MeasureWidth(longer, size, isBold) > width)
            {
                yield return line;
                line = word;
            }
            else
            {
                line = longer;
            }
        }
        yield return line;
    }

    private static string Format(float value)
    {
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
