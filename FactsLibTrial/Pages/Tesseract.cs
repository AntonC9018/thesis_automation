using System.Diagnostics;
using System.Text.RegularExpressions;

namespace FactsLibTrial.Pages;

public sealed class TesseractException(string message) : Exception(message);

/// <summary>Runs the installed `tesseract`, which needs the models ron, rus, eng and osd.</summary>
public static partial class Tesseract
{
    /// <summary>Below this, Tesseract is guessing the orientation. The old code has the same limit.</summary>
    private const double MinOrientationConfidence = 1;

    /// <summary>Returns by how many degrees to turn the image clockwise so that it can be read.</summary>
    public static async Task<int> FindRotation(byte[] image, int dpi, CancellationToken cancellationToken)
    {
        var result = await Run(image, dpi, language: "osd", pageSegmentationMode: "0", cancellationToken);
        if (result.ExitCode != 0)
        {
            // It also fails if there is too little text, for example on a blank page.
            return 0;
        }
        var match = OrientationRegex.Match(result.Output);
        if (!match.Success)
        {
            throw new TesseractException($"There is no orientation in '{result.Output}'.");
        }
        var confidence = double.Parse(match.Groups["confidence"].ValueSpan);
        return confidence < MinOrientationConfidence
            ? 0
            : int.Parse(match.Groups["degrees"].ValueSpan);
    }

    public static async Task<string> Read(
        byte[] image,
        int dpi,
        string language,
        CancellationToken cancellationToken)
    {
        var result = await Run(image, dpi, language, pageSegmentationMode: "3", cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new TesseractException(result.Errors);
        }
        return result.Output;
    }

    private static async Task<Result> Run(
        byte[] image,
        int dpi,
        string language,
        string pageSegmentationMode,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("tesseract")
        {
            ArgumentList =
            {
                "stdin",
                "stdout",
                "-l",
                language,
                "--psm",
                pageSegmentationMode,
                // The images do not say it, and with a wrong guess whole table rows get lost.
                "--dpi",
                $"{dpi}",
            },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The pages already run in parallel.
        start.Environment["OMP_THREAD_LIMIT"] = "1";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardInput.BaseStream.WriteAsync(image, cancellationToken);
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken);
        return new(
            ExitCode: process.ExitCode,
            Output: await output,
            Errors: await errors);
    }

    private readonly record struct Result(
        int ExitCode,
        string Output,
        string Errors);

    [GeneratedRegex(@"Rotate: (?<degrees>\d+)\s+Orientation confidence: (?<confidence>[\d.]+)")]
    private static partial Regex OrientationRegex { get; }
}
