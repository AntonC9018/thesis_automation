using Microsoft.Extensions.Options;
using ScheduleLib.Helper;
using Tesseract;

public sealed class ScannedThesisDocumentsRecognizer : IDisposable
{
    private readonly OneForEachEnumMemberArray<DocumentLanguage, TesseractEngine> _engines;

    public ScannedThesisDocumentsRecognizer(IOptions<ScannedThesisDocumentsRecognizerSettings> opts)
    {
        var settings = opts.Value;
        _engines = new();
        foreach (var e in _engines)
        {
            string language = e.Key switch
            {
                DocumentLanguage.Ru => "rus",
                DocumentLanguage.Ro => "ron",
                _ => throw new NotSupportedException(),
            };
            e.Value = new TesseractEngine(settings.TesseractTrainedModelsDataPath, language, settings.EngineMode);
        }
    }

    public void Dispose()
    {
        foreach (var x in _engines)
        {
            x.Value.Dispose();
        }
    }

    public async Task<ExtractedThesisDocumentInfo?> Recognize(string filePath, CancellationToken cancellationToken)
    {
        // ...
    }
}

public sealed class ScannedThesisDocumentsRecognizerSettings
{
    public required string TesseractTrainedModelsDataPath { get; set; }
    public EngineMode EngineMode { get; set; } = EngineMode.Default;
}

public enum ThesisDocumentType
{
    Aviz,
    Formular,
    TitlePage,
    Declaration,
}

public enum DocumentLanguage
{
    Ru,
    Ro,
}

public sealed class ExtractedThesisDocumentInfo
{
    public required ThesisDocumentType Type { get; init; }
    public required DocumentLanguage DocumentLanguage { get; init; }
    public string? StudentName { get; init; }
    public string? ThesisTitle { get; init; }
}

