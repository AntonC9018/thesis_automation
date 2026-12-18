using SkiaSharp;
using Svg.Skia.TypefaceProviders;

namespace MockCohort.Rendering;

/// <summary>
/// The fonts come with the generator, so the pages do not depend on what the computer has installed.
/// </summary>
public sealed class FontSet : ITypefaceProvider, IDisposable
{
    public const string FamilyName = "Liberation Serif";

    private readonly SKTypeface _regular = Load("LiberationSerif-Regular.ttf");
    private readonly SKTypeface _bold = Load("LiberationSerif-Bold.ttf");

    private static SKTypeface Load(string fileName)
    {
        var assembly = typeof(FontSet).Assembly;
        using var stream = assembly.GetManifestResourceStream($"Fonts/{fileName}")
            ?? throw new InvalidOperationException($"The font '{fileName}' is not embedded.");
        using var data = SKData.Create(stream);
        return SKTypeface.FromData(data);
    }

    public float MeasureWidth(string text, float size, bool isBold)
    {
        using var font = new SKFont(isBold ? _bold : _regular, size);
        return font.MeasureText(text);
    }

    public SKTypeface? FromFamilyName(
        string fontFamily,
        SKFontStyleWeight fontWeight,
        SKFontStyleWidth fontWidth,
        SKFontStyleSlant fontStyle)
    {
        if (fontFamily != FamilyName)
        {
            return null;
        }
        return fontWeight >= SKFontStyleWeight.SemiBold ? _bold : _regular;
    }

    public void Dispose()
    {
        _regular.Dispose();
        _bold.Dispose();
    }
}
