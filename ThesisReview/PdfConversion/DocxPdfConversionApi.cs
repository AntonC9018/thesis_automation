using System.Collections.Immutable;
using System.Text;
using DocumentDatabase;
using UglyToad.PdfPig.Outline;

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

    public static ValueTask<IDocxPdfConverter?> CreateImpl(
        ErrorSink errorSink,
        CancellationToken cancellationToken)
    {
        return CreateImpl(Default, errorSink, cancellationToken);
    }

    public static async ValueTask<IDocxPdfConverter?> CreateImpl(
        DocxConversionApiSettings settings,
        ErrorSink errorSink,
        CancellationToken cancellationToken)
    {
        foreach (var factory in settings.PdfConverterFactories)
        {
            var implementation = await factory(new(errorSink), cancellationToken);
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
        DocumentConversionBatch batch,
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

public readonly record struct DocumentBatchBuilder(
    ImmutableArray<DocumentConversionData>.Builder Documents)
{
    public void AddDocument(DocumentConversionData data)
    {
        Documents.Add(data);
    }
    public static DocumentBatchBuilder Create()
    {
        return new(ImmutableArray.CreateBuilder<DocumentConversionData>());
    }
    public DocumentConversionBatch Build(DocumentDb db)
    {
        return new(Documents.ToImmutable(), db);
    }
}

public readonly record struct DocumentConversionBatch(
    ImmutableArray<DocumentConversionData> Documents,
    DocumentDb Database);

public sealed class ErrorSink
{
    private readonly List<object> _errors = [];
    public List<object> Errors => _errors;

    public void Add<TError>(TError error)
        where TError : notnull
    {
        _errors.Add(error);
    }

    public void ThrowIfHasErrors()
    {
        if (_errors.Count == 0)
        {
            return;
        }
        throw new AggregatedException(this);
    }
}

public sealed class AggregatedException(ErrorSink _errors) : Exception
{
    public ErrorSink ErrorSink => _errors;
    public override string Message
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var e in _errors.Errors)
            {
                sb.AppendLine(e.ToString());
            }
            var ret = sb.ToString();
            return ret;
        }
    }
}

public delegate ValueTask<IDocxPdfConverter?> DocxPdfConverterFactory(
    ConditionalFactoryErrorSink ErrorSink,
    CancellationToken cancellationToken);

