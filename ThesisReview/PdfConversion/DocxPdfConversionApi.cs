using System.Collections.Immutable;
using DocumentDatabase;

namespace WordPdfConversion;

public static class DocxPdfConversionApi
{
    public static DocxConversionApiSettings Default = new()
    {
        PdfConverterFactories = CreateDefaultCandidateFactories(),
    };

    public static List<DocxPdfConverterFactory> CreateDefaultCandidateFactories()
    {
        var word = WordDocxPdfConverter.Factory;

        int count = 1;
        if (word.CanCreate)
        {
            count++;
        }

        var factories = new List<DocxPdfConverterFactory>(count);
        if (word.CanCreate)
        {
            factories.Add(word.Create);
        }

        factories.Add(LibreOfficeDocxPdfConverter.TryCreate);
        return factories;
    }

    public static async ValueTask<IDocxPdfConverter?> CreateImpl(
        DocxConversionApiSettings settings,
        CancellationToken cancellationToken)
    {
        foreach (var factory in settings.PdfConverterFactories)
        {
            var implementation = await factory(cancellationToken);
            if (implementation is not null)
            {
                return implementation;
            }
        }
        return null;
    }
}

public readonly record struct DocxPdfConversionError(
    DocumentId DocumentId,
    Exception? RecordedException,
    ErrorReason Reason);

public enum ErrorReason
{
    CouldNotDeterminePageCount,
    InputError,
    OutputError,
}

public readonly struct DocxPdfConversionErrorSink(ErrorSink Sink)
{
    public void AddError(DocxPdfConversionError error)
    {
        Sink.Add(error);
    }
}

public interface IDocxPdfConverter
{
    public ValueTask ToPdf(
        DocumentBatch batch,
        DocxPdfConversionErrorSink errorSink,
        CancellationToken cancellationToken);
}


public sealed class DocxConversionApiSettings
{
    public required List<DocxPdfConverterFactory> PdfConverterFactories { get; set; }
}

public readonly record struct DocumentConversionData(
    DocumentId InputDocumentId,
    DocumentId OutputDocumentId);

public readonly record struct DocumentBatch(
    ImmutableArray<DocumentConversionData> Documents,
    DocumentDb Database);

public sealed class ErrorSink
{
    private readonly List<object> _errors = [];

    public void Add<TError>(TError error)
        where TError : notnull
    {
        _errors.Add(error);
    }
}

public delegate ValueTask<IDocxPdfConverter?> DocxPdfConverterFactory(
    ConditionalFactoryErrorSink ErrorSink,
    CancellationToken cancellationToken);

