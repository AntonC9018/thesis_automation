using System.Runtime.InteropServices;

namespace DocumentDatabase;

public readonly record struct DocumentId(int Value);

public sealed class DocumentDb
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

    public DocumentAccessor AddDocument(RequiredDocumentData data)
    {
        var index = _documents.Count;
        CollectionsMarshal.SetCount(_documents, _documents.Count + 1);
        _documents[index] = new(data);
        var id = new DocumentId(index);
        return Get(id);
    }
}

public readonly record struct FilePath(
    string Value);

public readonly record struct DocumentFormat(string Extension)
{
    public string FormatFileName(string fileNameWithoutExtension) => $"{fileNameWithoutExtension}.{Extension}";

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

    public async ValueTask<Stream> ReadStream(CancellationToken cancellationToken)
    {
        ref var data = ref Data;
        if (data.ReadStream is { } s)
        {
            return s;
        }

        data.ReadStream = new FileStream(
            data.FilePath.Value,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite);
    }

    public ValueTask<Stream> WriteStream(CancellationToken cancellationToken)
    {
    }

    public string FullPath
    {
        get
        {
        }
    }
    public string FilePath
    {
        get
        {
        }
    }

    public async ValueTask CloseStreams(CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        ref var data = ref Data;
        if (data.ReadStream is { } readStream)
        {
            await readStream.DisposeAsync();
            data.ReadStream = null;
        }
        if (data.WriteStream is { } writeStream)
        {
            await writeStream.DisposeAsync();
            data.WriteStream = null;
        }
    }
}

