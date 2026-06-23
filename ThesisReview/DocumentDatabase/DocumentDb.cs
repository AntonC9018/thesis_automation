using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ScheduleLib.Helper;

namespace DocumentDatabase;

public readonly record struct DocumentId(int Value) : IComparable<DocumentId>
{
    public int CompareTo(DocumentId other)
    {
        return Value - other.Value;
    }
}

public readonly record struct BasePathId(int Value)
{
    public bool HasValue => Value >= 0;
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

public enum DocumentType
{
    None = -1,
    ScannedPdf,
    ScannedImage,
    ThesisPdf,
    Aviz,
    Formular,
    AntiplagiatReport,
    ZipPackage,
}

public enum BasePathTag
{
    None = -1,
    ScannedPdf = DocumentType.ScannedPdf,
    ScannedImage = DocumentType.ScannedImage,
    ThesisPdf = DocumentType.ThesisPdf,
    Aviz = DocumentType.Aviz,
    Formular = DocumentType.Formular,
    AntiplagiatReports = DocumentType.AntiplagiatReport,
    ZipPackage = DocumentType.ZipPackage,
    Reserved1,
    AfterDocumentType = Reserved1,
    Reserved2,
    Reserved3,
    Reserved4,
    Reserved5,
    Reserved6,
    Reserved7,
    Reserved8,
    Reserved9,
    Reserved10,
    Reserved11,
    Reserved12,
    Reserved13,
    Reserved14,
    Reserved15,
    Reserved16,
    Mixed,
    Service,
    Temp,
}

public static class DocumentTypeHelper
{
    public static BasePathTag AsBasePathTag(this DocumentType dt)
    {
        return (BasePathTag) dt;
    }

    public static EnumBitArray<BasePathTag> PossibleBasePathTags(this EnumBitArray<DocumentType> dt)
    {
        var ret = new EnumBitArray<BasePathTag>();
        if (dt.IsEmpty)
        {
            return ret;
        }
        ret = ret.UnionWith(new(dt.AsUnsized()));
        ret.Set(BasePathTag.Mixed);
        return ret;
    }

    public static EnumBitArray<DocumentType> PossibleDocumentTypes(this BasePathTag tag)
    {
        var ret = new EnumBitArray<DocumentType>();
        if (tag == BasePathTag.None)
        {
            return ret;
        }
        if (tag >= 0 && tag < BasePathTag.AfterDocumentType)
        {
            ret.Set((DocumentType) tag);
        }
        else if (tag == BasePathTag.Mixed)
        {
            ret = EnumBitArray<DocumentType>.AllSet;
        }
        return ret;
    }
}

public struct BasePathData
{
    public required BasePath BasePath { get; init; }
    public BasePathTag Tag { get; init; }

    public readonly bool HasValue => BasePath.HasValue && Tag != BasePathTag.None;

    public static BasePathData Null => new()
    {
        BasePath = BasePath.Null,
        Tag = BasePathTag.None,
    };
}

public readonly struct Reserved<T>
{
    static Reserved()
    {
        if (Marshal.SizeOf<T>() != sizeof(int))
        {
            throw new InvalidOperationException("Must be an int or a wrapped int");
        }
    }

    private readonly T _first;
    private readonly int _count;

    internal Reserved(T first, int count)
    {
        _first = first;
        _count = count;
    }

    public struct Enumerator(Reserved<T> _self)
    {
        private int _offset = -1;

        public bool MoveNext()
        {
            _offset++;
            if (_offset == _self._count)
            {
                return false;
            }
            return true;
        }

        public DocumentId Current
        {
            get
            {
                var c = _self._first;
                var val = Unsafe.As<T, int>(ref c);
                return new(val + _offset);
            }
        }
    }

    public Enumerator GetEnumerator() => new Enumerator(this);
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

    private static Reserved<T> Reserve<T, V>(
        List<V> storage, 
        V defaultValue,
        int count)
    {
        var start = storage.Count;
        CollectionsMarshal.SetCount(storage, start + count);
        for (int i = start; i < start + count; i++)
        {
            storage[i] = defaultValue;
        }
        T startWrapped = Unsafe.As<int, T>(ref start);
        return new(startWrapped, count);
    }

    public Reserved<DocumentId> ReserveDocuments(int count)
    {
        return Reserve<DocumentId, DocumentData>(_documents, default, count);
    }
    public Reserved<BasePathId> ReserveBasePaths(int count)
    {
        return Reserve<BasePathId, BasePathData>(_basePaths, BasePathData.Null, count);
    }

    public BasePathAccessor GetBasePath(BasePathId id)
    {
        if (!id.HasValue)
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

    // TODO: convert into struct enumerators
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
    public IEnumerable<BasePathAccessor> GetBasePaths()
    {
        for (var i = 0; i < _basePaths.Count; i++)
        {
            if (_basePaths[i].HasValue)
            {
                yield return GetBasePath(new(i));
            }
        }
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
    }

    public void InitializeDocument(DocumentId id, RequiredDocumentData data)
    {
        ref var d = ref GetTempDataRef(id);
        Debug.Assert(!d.Data.HasValue);
        d = new(data);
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
}
