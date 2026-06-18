using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace DocumentDatabase;

public readonly record struct DocumentId(int Value);
public readonly record struct BasePathId(int Value)
{
    public bool HasValue => Value is -1;
    public static BasePathId None => new(-1);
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

public readonly record struct BasePath
{
    public string? Value { get; }
    public BasePath(string? value)
    {
        if (value != null)
        {
            Debug.Assert(Path.GetFullPath(value) == value);
        }
        Value = value;
    }

    public static BasePath Null => new(null);
    [MemberNotNullWhen(true, nameof(Value))]
    public bool HasValue => Value is not null;

    public static implicit operator string(BasePath self) => self.Value ?? "";
}

public readonly struct BasePathAccessor(BasePathId _id, BasePathData _data)
{
    public BasePathId Id => _id;
    public BasePathData Data => _data;
    public readonly BasePath BasePath => _data.BasePath;
    public readonly BasePathTag Tag => _data.Tag;
}

public enum BasePathTag
{
    None,
    ScannedPdf,
    ScannedPng,
    ThesisPdf,
    Aviz,
    Formular,
    Mixed,
    AntiplagiatReports,
    Service,
    Temp,
}

public struct BasePathData
{
    public required BasePath BasePath { get; init; }
    public BasePathTag Tag { get; init; }

    public static BasePathData Null => new()
    {
        BasePath = BasePath.Null,
        Tag = BasePathTag.None,
    };
}

public sealed class DocumentDb : IDocumentDb, IAsyncDisposable
{
    private readonly List<BasePathData> _basePaths = new();
    private readonly List<DocumentData> _documents = new();

    public DocumentDb Source => this;

    internal ref DocumentData GetTempDataRef(DocumentId id)
    {
        return ref CollectionsMarshal.AsSpan(_documents)[id.Value];
    }

    public BasePathAccessor GetBasePath(BasePathId id)
    {
        if (id.HasValue)
        {
            return new();
        }
        return new(id, _basePaths[id.Value]);
    }

    public BasePathAccessor EnsureBasePath(BasePathData basePath)
    {
        var id = _basePaths.Count;
        _basePaths.Add(basePath);
        return GetBasePath(new(id));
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

    public async ValueTask DisposeAsync()
    {
        for (int i = 0; i < _documents.Count; i++)
        {
            var id = new DocumentId(i);
            var doc = Get(id);
            await doc.CloseStreams(CancellationToken.None);
        }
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

public struct RequiredDocumentData()
{
    public BasePathId BasePath { get; init; } = BasePathId.None;
    public required FilePath FilePath { get; init; }
    public required DocumentFormat DocumentFormat { get; init; }
}

internal struct DocumentData : IAsyncDisposable
{
    public DocumentData(RequiredDocumentData data)
    {
        Data = data;
    }

    public readonly RequiredDocumentData Data;
    // public FileInfo? FileInfo;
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
            FullPath,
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
