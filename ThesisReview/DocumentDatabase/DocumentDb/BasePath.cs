namespace DocumentDatabase;


public enum BasePathEventType
{
    Added,
    // Initialized,
}

public readonly record struct BasePathEvent(
    BasePathEventType Type,
    BasePathAccessor BasePath);

partial interface IDocumentEvents
{
    public void BasePathEvent(BasePathEvent ev);
}

partial class DocumentDb
{
    private readonly List<BasePathData> _basePaths = new();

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
        var ret = GetBasePath(new(id));
        Events.BasePathAdded(ret);
        return ret;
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

public readonly record struct BasePathId(int Value)
{
    public bool HasValue => Value >= 0;
    public static BasePathId None => new(-1);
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

public readonly struct BasePathAccessor(
    BasePathId _id,
    BasePathData _data)
{
    public BasePathId Id => _id;
    public BasePathData Data => _data;
    public readonly BasePath BasePath => _data.BasePath;
    public readonly BasePathTag Tag => _data.Tag;
}
