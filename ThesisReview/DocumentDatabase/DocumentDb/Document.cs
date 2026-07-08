using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DocumentDatabase;

public enum DocumentEventType
{
    Added,
    Initialized,
    DeletedFromStorage,
    RestoredInStorage,
    Updated,
}

public readonly record struct DocumentEvent(
    DocumentEventType Type,
    DocumentAccessor Document);

partial interface IDocumentEvents
{
    public void DocumentEvent(DocumentEvent ev);
}

partial class DocumentDb
{
    private readonly List<DocumentData> _documents = new();

    internal ref DocumentData GetTempDataRef(DocumentId id)
    {
        return ref CollectionsMarshal.AsSpan(_documents)[id.Value];
    }

    public DocumentAccessor Get(DocumentId id)
    {
        return new(id, this);
    }

    // TODO: convert into struct enumerator
    public IEnumerable<DocumentAccessor> GetDocuments()
    {
        for (var i = 0; i < _documents.Count; i++)
        {
            if (_documents[i].Data.HasValue)
            {
                yield return Get(new(i));
            }
        }
    }

    public DocumentAccessor EnsureDocument(RequiredDocumentData data)
    {
        var index = _documents.Count;
        CollectionsMarshal.SetCount(_documents, _documents.Count + 1);
        _documents[index] = new(data);
        var id = new DocumentId(index);
        var ret = Get(id);
        Events.DocumentEvent(new(DocumentEventType.Added, ret));
        return ret;
    }

    public void InitializeDocument(DocumentId id, RequiredDocumentData data)
    {
        ref var d = ref GetTempDataRef(id);
        Debug.Assert(!d.Data.HasValue);
        d = new(data);
        Events.DocumentEvent(new(DocumentEventType.Initialized, Get(id)));
    }
}

public readonly record struct DocumentId(int Value) : IComparable<DocumentId>
{
    public int CompareTo(DocumentId other)
    {
        return Value - other.Value;
    }
}

public readonly record struct OptionalDocumentId(int Value)
{
    public bool HasValue => Value >= 0;
    public DocumentId Id => HasValue 
        ? new(Value)
        : throw new InvalidOperationException("No value");
    public static OptionalDocumentId Null => new(-1);
    public static implicit operator OptionalDocumentId(DocumentId id) => new(id.Value);

    public bool TryGetValue(out DocumentId id)
    {
        id = new(Value);
        return HasValue;
    }
}

public readonly record struct FullFilePath(
    string Value)
{
    public static implicit operator string(FullFilePath self) => self.Value;
}

public readonly record struct FilePath(
    string Value)
{
    public bool HasValue => Value != null;

    public FilePath SetExtension(DocumentFormat format)
    {
        var span = Value.AsSpan();
        var extStartIndex = span.LastIndexOf('.');
        if (extStartIndex < 0)
        {
            extStartIndex = span.Length;
        }
        var slice = span[.. extStartIndex];
        return new(format.FormatFileName(slice));
    }

    public static FilePath CreateRelativeToBasePath(BasePath basePath, string fullFilePath)
    {
        if (!basePath.HasValue)
        {
            return new(fullFilePath);
        }
        return new(fullFilePath[(basePath.Value.Length + 1) ..]);
    }

    public static implicit operator string(FilePath self) => self.Value;
}

public readonly record struct DocumentFormat(string Extension)
{
    public string FormatFileName(ReadOnlySpan<char> fileNameWithoutExtension) 
        => new($"{fileNameWithoutExtension}.{Extension}");

    public override string ToString() => Extension;
    public string ToString(string? format, IFormatProvider? formatProvider) => Extension;

    public bool TryFormat(
        Span<char> destination,
        out int charsWritten,
        ReadOnlySpan<char> format,
        IFormatProvider? provider)
    {
        _ = format;
        return destination.TryWrite(provider, $"{Extension}", out charsWritten);
    }

    public bool Equals(DocumentFormat other)
    {
        return string.Equals(Extension, other.Extension, StringComparison.OrdinalIgnoreCase);
    }
    public override int GetHashCode()
    {
        return Extension.GetHashCode(StringComparison.OrdinalIgnoreCase);
    }

    public static DocumentFormat InferFromFilePath(ReadOnlySpan<char> file)
    {
        var dotext = Path.GetExtension(file);
        var ext = dotext[1 ..];
        // TODO: May want to use a pool
        return new(ext.ToString());
    }

    public static DocumentFormat Pdf => new("pdf");
    public static DocumentFormat Docx => new("docx");
    public static DocumentFormat Png => new("png");
    public static DocumentFormat Zip => new("zip");
}

public struct RequiredDocumentData()
{
    public BasePathId BasePath { get; init; } = BasePathId.None;
    public required DocumentType DocumentType { get; init; }
    public required FilePath FilePath { get; init; }
    public required DocumentFormat DocumentFormat { get; init; }

    public bool HasValue => FilePath.HasValue;
}

internal struct DocumentData : IAsyncDisposable
{
    public DocumentData(RequiredDocumentData data)
    {
        Data = data;
    }

    public readonly RequiredDocumentData Data;
    // public FileInfo? FileInfo;

    public async ValueTask DisposeAsync()
    {
    }
}

public readonly record struct DocumentAccessor
{
    public readonly DocumentId Id;
    internal readonly DocumentDb Database;

    internal DocumentAccessor(DocumentId id, DocumentDb db)
    {
        Id = id;
        Database = db;
    }

    private ref DocumentData Data => ref Database.GetTempDataRef(Id);

    public DocumentFormat Format => Data.Data.DocumentFormat;

    public Stream OpenReadStream()
    {
        ref var data = ref Data;

        var ret = new FileStream(
            FullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        return ret;
    }

    // public ValueTask<Stream> WriteStream(CancellationToken cancellationToken)
    // {
    // }

    public FullFilePath FullPath
    {
        get
        {
            ref readonly var d = ref Data.Data;
            var basePath = Database.GetBasePath(d.BasePath);
            var basePathStr = basePath.BasePath.Value ?? Directory.GetCurrentDirectory();
            var ret = Path.Combine(basePathStr, d.FilePath);
            return new(ret);
        }
    }
    public FilePath FilePath
    {
        get
        {
            return Data.Data.FilePath;
        }
    }

    public BasePathId BasePathId
    {
        get
        {
            return Data.Data.BasePath;
        }
    }
    public BasePathAccessor BasePath
    {
        get
        {
            var bp = Database.GetBasePath(BasePathId);
            return bp;
        }
    }

    public DocumentType DocumentType
    {
        get
        {
            return Data.Data.DocumentType;
        }
    }

    public bool CheckExists() => File.Exists(FullPath);
}

