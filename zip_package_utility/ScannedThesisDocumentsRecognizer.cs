using Microsoft.Extensions.Options;
using ScheduleLib.Helper;
using Tesseract;
using ThesisReview;

public sealed class ScannedThesisDocumentsRecognizer
{
    private readonly OneForEachEnumMemberArray<WrittenThesisLanguage, TesseractEngine> _engines;

    public ScannedThesisDocumentsRecognizer(IOptions<ScannedThesisDocumentsRecognizerSettings> opts)
    {
        var settings = opts.Value;
        _engines = new();
        foreach (var e in _engines)
        {
            string language = e.Key switch
            {
                WrittenThesisLanguage.Ru => "rus",
                WrittenThesisLanguage.Ro => "ron",
                _ => throw new NotSupportedException(),
            };
            e.Value = new TesseractEngine(settings.TesseractTrainedModelsDataPath, language, settings.EngineMode);
        }
    }

    
}

public sealed class ScannedThesisDocumentsRecognizerSettings
{
    public required string TesseractTrainedModelsDataPath { get; set; }
    public EngineMode EngineMode { get; set; } = EngineMode.Default;
}

public interface IThesisDocumentInfo
{
}

public sealed class ThesisTitlePage : IThesisDocumentInfo
{
}

