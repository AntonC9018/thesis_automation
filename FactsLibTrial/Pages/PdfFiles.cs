using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace FactsLibTrial.Pages;

public sealed class UnsupportedScanException(string message) : Exception(message);

/// <param name="Content">A JPEG.</param>
public readonly record struct PageImage(
    int Number,
    byte[] Content,
    int Dpi);

public static class PdfFiles
{
    private const int PointsPerInch = 72;
    private const int JpegQuality = 90;

    /// <summary>Returns the image that each page of a scan consists of.</summary>
    public static IEnumerable<PageImage> ReadScan(Stream pdf)
    {
        using var document = PdfDocument.Open(pdf);
        foreach (var page in document.GetPages())
        {
            var images = page.GetImages().ToArray();
            if (images is not [var image] || !IsJpeg(image.RawBytes))
            {
                throw new UnsupportedScanException($"Page {page.Number} is not exactly one JPEG.");
            }
            yield return new(
                Number: page.Number,
                Content: image.RawBytes.ToArray(),
                Dpi: (int) Math.Round(image.WidthInSamples * PointsPerInch / page.Width));
        }
    }

    private static bool IsJpeg(ReadOnlySpan<byte> content)
    {
        return content.StartsWith((ReadOnlySpan<byte>) [0xFF, 0xD8, 0xFF]);
    }

    public static byte[] Rotate(byte[] jpeg, int clockwiseDegrees)
    {
        if (clockwiseDegrees == 0)
        {
            return jpeg;
        }
        using var source = SKBitmap.Decode(jpeg);
        var isOnItsSide = clockwiseDegrees is 90 or 270;
        using var target = new SKBitmap(
            width: isOnItsSide ? source.Height : source.Width,
            height: isOnItsSide ? source.Width : source.Height);
        using (var canvas = new SKCanvas(target))
        {
            canvas.Translate(target.Width / 2f, target.Height / 2f);
            canvas.RotateDegrees(clockwiseDegrees);
            canvas.Translate(-source.Width / 2f, -source.Height / 2f);
            canvas.DrawBitmap(source, 0, 0);
        }
        using var encoded = target.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return encoded.ToArray();
    }

    public static string[] ReadPageTexts(Stream pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. document.GetPages().Select(ReadLines)];
    }

    private static string ReadLines(Page page)
    {
        var lines = page.GetWords()
            .GroupBy(x => Math.Round(x.Letters[0].StartBaseLine.Y))
            .OrderByDescending(x => x.Key)
            .Select(x => string.Join(' ', x.OrderBy(y => y.BoundingBox.Left).Select(y => y.Text)));
        return string.Join('\n', lines);
    }

    /// <summary>Makes a PDF of images, and of pages of another PDF between the first and the last ones.</summary>
    /// <param name="before">JPEGs.</param>
    /// <param name="pages">The pages to copy from <paramref name="source" />, counted from 1.</param>
    /// <param name="after">JPEGs.</param>
    public static byte[] Combine(
        IEnumerable<byte[]> before,
        Stream source,
        IEnumerable<int> pages,
        IEnumerable<byte[]> after)
    {
        using var document = PdfDocument.Open(source);
        using var builder = new PdfDocumentBuilder();
        AddImages(builder, before);
        foreach (var number in pages)
        {
            builder.AddPage(document, number);
        }
        AddImages(builder, after);
        return builder.Build();
    }

    public static byte[] FromImage(byte[] jpeg)
    {
        using var builder = new PdfDocumentBuilder();
        AddImages(builder, [jpeg]);
        return builder.Build();
    }

    private static void AddImages(PdfDocumentBuilder builder, IEnumerable<byte[]> jpegs)
    {
        const double a4Width = 595;
        foreach (var jpeg in jpegs)
        {
            var info = SKBitmap.DecodeBounds(jpeg);
            var height = a4Width * info.Height / info.Width;
            var page = builder.AddPage(width: a4Width, height: height);
            page.AddJpeg(jpeg, new PdfRectangle(x1: 0, y1: 0, x2: a4Width, y2: height));
        }
    }
}
