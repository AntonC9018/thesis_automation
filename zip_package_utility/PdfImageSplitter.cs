using Tesseract;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Graphics.Colors;
using UglyToad.PdfPig.Rendering.Skia;
using UniversityModels;

public delegate string RegisterOutput(
    int pageNumber);

public static class PdfImageSplitter
{
    public static ValueTask SplitToImages(
        Stream pdfStream,
        RegisterOutput registerOutput,
        CancellationToken cancellationToken,
        float scale = 4.27f)
    {
        using var document = PdfDocument.Open(pdfStream, SkiaRenderingParsingOptions.Instance);
        document.AddSkiaPageFactory();

        _ = cancellationToken;
 
        for (int pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            string outputPath = registerOutput(pageNumber);
 
            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
 
            using var pngStream = document.GetPageAsPng(pageNumber, scale: scale, quality: 1);
            using var fileStream = File.Create(outputPath);
            pngStream.CopyTo(fileStream);
        }
        return ValueTask.CompletedTask;
    }
}

