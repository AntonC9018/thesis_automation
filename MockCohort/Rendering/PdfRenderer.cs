using System.Diagnostics;
using MockCohort.Pages;
using MockCohort.Plan;
using SkiaSharp;
using Svg.Skia;

namespace MockCohort.Rendering;

public sealed class PdfRenderer(FontSet _fonts)
{
    public const int ScanDpi = 200;
    private const float PointsPerInch = 72;
    private const int ScanWidth = (int) (SvgPage.Width / PointsPerInch * ScanDpi);
    private const int ScanHeight = (int) (SvgPage.Height / PointsPerInch * ScanDpi);

    // The time of writing would make each file different.
    private static readonly SKDocumentPdfMetadata Metadata = new()
    {
        Creation = DateTime.UnixEpoch,
        Modified = DateTime.UnixEpoch,
        RasterDpi = ScanDpi,
        EncodingQuality = 101,
    };

    public readonly record struct PageToScan(
        string Svg,
        PageCondition Condition,
        DeterministicRandom Random);

    /// <summary>Writes pages with real text, like the PDFs students export.</summary>
    public void WriteTextPdf(Stream output, IEnumerable<string> svgPages)
    {
        using var document = SKDocument.CreatePdf(output, Metadata);
        foreach (var svgPage in svgPages)
        {
            using var svg = Load(svgPage);
            var canvas = document.BeginPage(SvgPage.Width, SvgPage.Height);
            canvas.DrawPicture(svg.Picture);
            document.EndPage();
        }
        document.Close();
    }

    /// <summary>Writes pages as images, like a scanner.</summary>
    public void WriteScanPdf(Stream output, IEnumerable<PageToScan> pages)
    {
        using var document = SKDocument.CreatePdf(output, Metadata);
        foreach (var page in pages)
        {
            using var image = Scan(page);
            var width = image.Width * PointsPerInch / ScanDpi;
            var height = image.Height * PointsPerInch / ScanDpi;
            var canvas = document.BeginPage(width, height);
            canvas.DrawImage(image, SKRect.Create(width, height));
            document.EndPage();
        }
        document.Close();
    }

    private SKSvg Load(string svgPage)
    {
        var svg = new SKSvg();
        svg.Settings.TypefaceProviders!.Clear();
        svg.Settings.TypefaceProviders.Add(_fonts);
        svg.FromSvg(svgPage);
        Debug.Assert(svg.Picture is not null);
        return svg;
    }

    private SKImage Scan(PageToScan page)
    {
        var isSideways = page.Condition.ClockwiseDegrees % 180 != 0;
        var info = new SKImageInfo(
            width: isSideways ? ScanHeight : ScanWidth,
            height: isSideways ? ScanWidth : ScanHeight,
            colorType: SKColorType.Gray8,
            alphaType: SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        using (var canvas = new SKCanvas(bitmap))
        {
            DrawSheet(canvas, info, page);
            if (page.Condition.IsNoisy)
            {
                DrawDirt(canvas, info, page.Random);
            }
        }
        AddGrain(bitmap, strength: page.Condition.IsNoisy ? 12 : 8, page.Random);

        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality: 70);
        return SKImage.FromEncodedData(jpeg);
    }

    private void DrawSheet(SKCanvas canvas, SKImageInfo info, PageToScan page)
    {
        var isNoisy = page.Condition.IsNoisy;
        var maxSkew = isNoisy ? 1f : 0.4f;
        var skew = page.Random.Next(min: -maxSkew, max: maxSkew);

        canvas.Clear(isNoisy ? new SKColor(226, 226, 226) : new SKColor(250, 250, 250));
        canvas.Translate(info.Width / 2f, info.Height / 2f);
        canvas.RotateDegrees(page.Condition.ClockwiseDegrees + skew);
        canvas.Scale(ScanDpi / PointsPerInch);
        canvas.Translate(-SvgPage.Width / 2, -SvgPage.Height / 2);

        using var svg = Load(page.Svg);
        using var blur = SKImageFilter.CreateBlur(
            sigmaX: isNoisy ? 0.3f : 0.1f,
            sigmaY: isNoisy ? 0.3f : 0.1f);
        using var paint = new SKPaint();
        paint.ImageFilter = blur;
        canvas.DrawPicture(svg.Picture, paint);
        canvas.ResetMatrix();
    }

    private static void DrawDirt(SKCanvas canvas, SKImageInfo info, DeterministicRandom random)
    {
        using var paint = new SKPaint();
        paint.IsAntialias = true;
        for (int i = 0; i < 150; i++)
        {
            paint.Color = new SKColor(0, 0, 0, alpha: (byte) (60 + random.Next(140)));
            canvas.DrawCircle(
                cx: random.Next(min: 0, max: info.Width),
                cy: random.Next(min: 0, max: info.Height),
                radius: random.Next(min: 0.5f, max: 2.2f),
                paint);
        }

        // The dark band a lid that is not quite closed leaves along the edge.
        using var shader = SKShader.CreateLinearGradient(
            start: new(0, 0),
            end: new(info.Width * 0.12f, 0),
            colors: [new SKColor(0, 0, 0, 80), new SKColor(0, 0, 0, 0)],
            mode: SKShaderTileMode.Clamp);
        using var bandPaint = new SKPaint();
        bandPaint.Shader = shader;
        canvas.DrawRect(info.Rect, bandPaint);
    }

    private static void AddGrain(SKBitmap bitmap, int strength, DeterministicRandom random)
    {
        foreach (ref var pixel in bitmap.GetPixelSpan())
        {
            var grain = random.Next(2 * strength + 1) - strength;
            pixel = (byte) Math.Clamp(pixel + grain, 0, 255);
        }
    }
}
