using System.Runtime.InteropServices;

namespace DocumentDatabase;

public readonly record struct DocumentId(int Value);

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

public sealed class DocumentDb : IDocumentDb
{
    private readonly List<DocumentData> _documents = new();

    public DocumentDb Source => this;

    internal ref DocumentData GetTempDataRef(DocumentId id)
    {
        return ref CollectionsMarshal.AsSpan(_documents)[id.Value];
    }

    public DocumentAccessor Get(DocumentId id)
    {
        return new(id, this);
    }

    public DocumentAccessor EnsureDocument(RequiredDocumentData data)
    {
        var index = _documents.Count;
        CollectionsMarshal.SetCount(_documents, _documents.Count + 1);
        _documents[index] = new(data);
        var id = new DocumentId(index);
        return Get(id);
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

    public static implicit operator string(FilePath self) => self.Value;
}

public readonly record struct DocumentFormat(string Extension)
{
    public string FormatFileName(ReadOnlySpan<char> fileNameWithoutExtension) => new($"{fileNameWithoutExtension}.{Extension}");

    public override string ToString() => $"{this}";
    public string ToString(string? format, IFormatProvider? formatProvider) => $"{this}";

    public bool TryFormat(
        Span<char> destination,
        out int charsWritten,
        ReadOnlySpan<char> format,
        IFormatProvider? provider)
    {
        _ = format;
        return destination.TryWrite(provider, $"{Extension}", out charsWritten);
    }

    public static DocumentFormat Pdf => new("pdf");
    public static DocumentFormat Docx => new("docx");
}

public struct RequiredDocumentData
{
    public required FilePath FilePath { get; init; }
    public required DocumentFormat DocumentFormat { get; init; }
}

internal struct DocumentData : IAsyncDisposable
{
    public DocumentData(RequiredDocumentData data) => Data = data;

    public readonly RequiredDocumentData Data;
    public Stream? ReadStream;
    public Stream? WriteStream;

    public async ValueTask DisposeAsync()
    {
        if (ReadStream != null)
        {
            await ReadStream.DisposeAsync();
        }
        if (WriteStream != null)
        {
            await WriteStream.DisposeAsync();
        }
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

    public Stream ReadStream()
    {
        ref var data = ref Data;
        if (data.ReadStream is { } s)
        {
            return s;
        }

        data.ReadStream = new FileStream(
            data.Data.FilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
        return data.ReadStream;
    }

    // public ValueTask<Stream> WriteStream(CancellationToken cancellationToken)
    // {
    // }

    public FullFilePath FullPath
    {
        get
        {
            var ret = Path.GetFullPath(Data.Data.FilePath);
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

    private ValueTask CloseStream(ref Stream? stream)
    {
        if (stream is { } s)
        {
            stream = null;
            return s.DisposeAsync();
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask CloseReadStream(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return CloseStream(ref Data.ReadStream);
    }
    public ValueTask CloseWriteStream(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return CloseStream(ref Data.WriteStream);
    }

    public ValueTask CloseStreams(CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        ref var data = ref Data;
        var closeWrite = CloseStream(ref Data.WriteStream);
        var closeRead = CloseStream(ref Data.ReadStream);
        // if (closeWrite.IsCompleted && closeRead.IsCompleted)
        // {
        //     return ValueTask.CompletedTask;
        // }
        return Await();

        async ValueTask Await()
        {
            await closeWrite;
            await closeRead;
        }
    }
}
