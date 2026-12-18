using System.Diagnostics;
using MockCohort.Plan;
using MockCohort.Rendering;

namespace MockCohort.Tests;

/// <summary>Runs the installed `tesseract`, which needs the models ron, rus, eng and osd.</summary>
public static class Tesseract
{
    public static async Task<string> Read(
        byte[] image,
        PageLanguage language,
        CancellationToken cancellationToken)
    {
        // 1 finds out the orientation of the page first.
        const string pageSegmentationMode = "1";

        var start = new ProcessStartInfo("tesseract")
        {
            ArgumentList =
            {
                "stdin",
                "stdout",
                "-l",
                language == PageLanguage.Ru ? "rus+eng" : "ron",
                "--psm",
                pageSegmentationMode,
                // The images do not say it, and with a wrong guess whole table rows get lost.
                "--dpi",
                $"{PdfRenderer.ScanDpi}",
            },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The pages already run in parallel.
        start.Environment["OMP_THREAD_LIMIT"] = "1";

        using var process = Process.Start(start)!;
        var text = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardInput.BaseStream.WriteAsync(image, cancellationToken);
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken);

        Assert.True(process.ExitCode == 0, await errors);
        return await text;
    }
}
