using CommandDotNet;

namespace ThesisReview.Cli;

// Parsed from CLI
sealed class GlobalSettingsArgs : IArgumentModel
{
    [Option("TesseractDataPath")]
    public string? TesseractDataPath { get; set; }

    [Option("ThesesWorkbookPath")]
    public string? ThesesWorkbookPath { get; set; }

    [Option("ThesesPath")]
    public string? ThesesPath { get; set; }

    [Option("ThesesSource")]
    public string? ThesesSource { get; set; }
}

sealed class ApplyGlobalSettingsOverrides(Ambient<GlobalSettingsArgs> _values) : 
    IConfigureOptions<ScannedThesisDocumentsRecognizerSettings>, 
    IConfigureOptions<ThesisWorkbookSettings>
{
    private GlobalSettingsArgs GetArgs()
    {
        var v = _values.Value;
        Debug.Assert(v is { }, "Must be set from args before any options are resolved");
        return v;
    }

    public void Configure(ScannedThesisDocumentsRecognizerSettings options)
    {
        var v = GetArgs();
        if (v.TesseractDataPath != null)
        {
            options.TesseractTrainedModelsDataPath = v.TesseractDataPath;
        }
    }

    public void Configure(ThesisWorkbookSettings options)
    {
        var v = GetArgs();
        if (v.ThesesSource != null)
        {
            if (!Enum.TryParse<ThesisImportSource>(
                    v.ThesesSource,
                    ignoreCase: true,
                    out var source))
            {
                throw new ArgumentException(
                    $"Unknown theses import source '{v.ThesesSource}'. Expected {nameof(ThesisImportSource.Workbook)} or {nameof(ThesisImportSource.FmiWebsiteJson)}.",
                    nameof(v.ThesesSource));
            }
            options.Source = source;
        }
        if (v.ThesesPath != null)
        {
            options.Path = v.ThesesPath;
        }
        else if (v.ThesesWorkbookPath != null)
        {
            options.Path = v.ThesesWorkbookPath;
        }
    }
}

