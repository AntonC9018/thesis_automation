using System.Collections;
using System.Diagnostics;
using FactDatabase.Usage;

namespace FactDatabase;

public readonly record struct Hash(string? Value)
{
    // Stub, should use SHA---
    public Hash(HashCode hashCode) : this("") => throw new NotImplementedException();
    // public Hash(Stream stream) : this("") => throw new NotImplementedException();
    public static Task<Hash> From(Stream stream, CancellationToken cancellationToken) 
        => throw new InvalidOperationException();
    public static Hash Empty => new((string?) null);
    public static Hash GetFullFactHash<T>(T fact) => throw new NotImplementedException();
}

public readonly record struct RunId(int Id);
public record struct Run
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; set; }
}

public readonly record struct ProvenanceRuleVersion(string Value)
    : IComparable<ProvenanceRuleVersion>
{
    public int CompareTo(ProvenanceRuleVersion other)
    {
        // Do an alphabetical comparison for now
        return Value.CompareTo(other.Value, StringComparison.Ordinal);
    }
}

// Should be expliclitly in a registry so there are no conflicts.
// Should be stored in DB and validated.
public readonly record struct RuleName(string Value);

public readonly record struct Creation(
    RuleName RuleName,
    ProvenanceRuleVersion RuleVersion,
    CreationMode Mode)
{
}

public enum CreationMode
{
    Procedural,
    Manual,
}

public readonly record struct FactId(int Id)
{
    public static implicit operator OptionalFactId(FactId self) => new(self);
}

public readonly record struct OptionalFactId(FactId Value)
{
    public bool HasValue => Value.Id >= 0;
    public static OptionalFactId Null => new(new(-1));
    public static OptionalFactId<T> CreateNull<T>() => OptionalFactId<T>.Null;
}

public readonly record struct FactId<TPayloadType>(FactId Id)
{
    public static implicit operator OptionalFactId<TPayloadType>(FactId<TPayloadType> self) => new(new(self.Id));
    public static implicit operator FactId(FactId<TPayloadType> self) => self.Id;
    public static implicit operator OptionalFactId(FactId<TPayloadType> self) => new(self.Id);
}

public readonly record struct OptionalFactId<T>(FactId<T> Value)
{
    public bool HasValue => Value.Id.Id >= 0;
    public static OptionalFactId<T> Null => new(new(new(-1)));

    public static implicit operator OptionalFactId(OptionalFactId<T> self) => new(self.Value);
}

public readonly record struct Fact<T>
{
    public readonly CommonFactData Common;
    public readonly T Data;

    public Fact(
        CommonFactData common,
        T data)
    {
        Common = common;
        Data = data;
    }
}

public readonly ref struct FactRef<T>
{
    public readonly T Data;
    public readonly CommonFactData CommonData;

    public FactRef(
        CommonFactData commonData,
        T data)
    {
        CommonData = commonData;
        Data = data;
    }
}

public sealed class CommonFactData
{
    public required DateTimeOffset CreatedAt { get; init; }
    public required Creation Creation { get; init; }
    public required RunId RunId { get; init; }
    public Hash InputDependenciesHash { get; init; } = Hash.Empty;
    public Hash FullContentHash { get; init; } = Hash.Empty;

    // NOTE: Stored in another table, won't be modified from client (I think)
    public FactCurrentness Currentness { get; internal set; }
}


public readonly struct FactAccessor<T>(FactAccessor _impl)
{
    public FactDb Db => _impl.Db;
    public FactId Id => _impl.Id;
    public T Data => _impl.Db.GetTempFactDataRef<T>(new(_impl.Id));
    public CommonFactData CommonData => _impl.CommonData;
    public FactRef<T> GetRef() => new(CommonData, Data);
}

public readonly struct FactAccessor(
    FactDb _db,
    FactId _id)
{
    public FactId Id => _id;
    public FactDb Db => _db;

    public CommonFactData CommonData => Db.GetTempCommonFactDataRef(_id);

    public bool Is<T>(out FactAccessor<T> typed)
    {
        if (_db.GetTypeOfId(_id) == typeof(T))
        {
            typed = new(this);
            return true;
        }
        typed = default;
        return false;
    }
    public FactAccessor<T> As<T>()
    {
        bool ok = Is<T>(out var ret);
        Debug.Assert(ok);
        return ret;
    }
}

public readonly struct OptionalFactAccessor(
    FactDb _db,
    OptionalFactId _id)
{
    public FactDb Db => _db;
    public OptionalFactId Id => _id;
    public bool HasValue => _id.HasValue;
    public FactAccessor Value
    {
        get
        {
            if (!_id.HasValue)
            {
                throw new InvalidOperationException("Id is null");
            }
            return new(_db, _id.Value);
        }
    }

    public bool Is<T>(out FactAccessor<T> typed)
    {
        if (!HasValue)
        {
            typed = default;
            return false;
        }
        return Value.Is(out typed);
    }
    public OptionalFactAccessor<T> As<T>()
    {
        if (!HasValue)
        {
            return new(this);
        }
        bool ok = Is<T>(out _);
        Debug.Assert(ok);
        return new(this);
    }
}

public readonly struct OptionalFactAccessor<T>(
    OptionalFactAccessor _impl)
{
    public FactDb Db => _impl.Db;
    public OptionalFactId Id => _impl.Id;
    public bool HasValue => _impl.HasValue;
    public FactAccessor<T> Value
    {
        get
        {
            return Db.Get(Id.Value).As<T>();
        }
    }
}

public sealed class FactDb
{
    public FactAccessor Get(FactId id) 
        => new(this, id);
    public FactAccessor<T> Get<T>(FactId<T> id) 
        => Get(id.Id).As<T>();
    public OptionalFactAccessor Get(OptionalFactId id) 
        => new(this, id);
    public OptionalFactAccessor<T> Get<T>(OptionalFactId<T> id) 
        => Get(new OptionalFactId(id.Value)).As<T>();

    internal T GetTempFactDataRef<T>(FactId<T> id) => throw new NotImplementedException();
    internal CommonFactData GetTempCommonFactDataRef(FactId id) => throw new NotImplementedException();

    public Type GetTypeOfId(FactId id) => throw new NotImplementedException();
    public NewFactsReadCollection GetNewFacts() => throw new NotImplementedException();
    public LoadedFactsCollection GetLoadedFacts() => throw new NotImplementedException();
    public LoadedFactsCollection<T> GetLoadedFacts<T>() => throw new NotImplementedException();
    public void Add<T>(Fact<T> fact) => throw new NotImplementedException();
    public FactDbModel Model => throw new NotImplementedException();
    public FactLookup Lookup => throw new NotImplementedException();
}

public sealed class FactLookup(FactDb _factDb)
{
    public NaturalKeyLookup<TKey> ByNaturalKey<TKey>()
    {
        return new(_factDb);
    }
}

public sealed class NaturalKeyLookup<TKey>(FactDb _factDb)
{
    public NaturalKeyLookup<TKey, TFact> ForFactType<TFact>()
        where TFact : INaturalKey<TKey>
    {
        var factType = _factDb.Model.FactTypes.First(f => f.ClrType == typeof(TFact));
        if (factType.NaturalKey.KeyType.ClrType != typeof(TKey))
        {
            throw new InvalidOperationException();
        }
        return new(
            _factDb,
            factType);
    }
}

public sealed class NaturalKeyLookup<TKey, TFact>(
    FactDb _factDb,
    FactTypeInfo _factTypeInfo)
{
    public OptionalFactId<TFact> Get(TKey key, FactCurrentness currentness)
    {
        _ = _factDb;
        _ = _factTypeInfo;
        _ = key;
        _ = currentness;
        throw new NotFiniteNumberException();
    }
    public OptionalFactId<TFact> Get(TKey key)
    {
        _ = _factDb;
        _ = _factTypeInfo;
        _ = key;
        throw new NotFiniteNumberException();
    }
}

public sealed class LoadedFactsCollection : IEnumerable<FactId>
{
    public IEnumerator<FactId> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class LoadedFactsCollection<T> : IEnumerable<FactAccessor<T>>
{
    public IEnumerator<FactAccessor<T>> GetEnumerator() => throw new NotImplementedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed class NewFactsReadCollection
{
    public IEnumerable<FactId> Ids { get; } = null!;
    public IEnumerable<Type> Types { get; } = null!;
    public IEnumerable<FactId> IdsByType(Type type) => throw new NotImplementedException();
}
