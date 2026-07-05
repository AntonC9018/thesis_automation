using System.Collections;
using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib.Helper.Helper;

namespace FactDatabase;

public readonly record struct Hash(string Value)
{
    // Stub, should use SHA---
    public Hash(HashCode hashCode) : this("") => throw new NotImplementedException();
}

public readonly record struct RunId(int Id);
public record struct Run
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; set; }
}

public union Creation(
    AutomaticCreation,
    ManualCreation)
{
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

public sealed record class AutomaticCreation(
    string RuleName,
    ProvenanceRuleVersion RuleVersion)
{
}

public sealed record class ManualCreation()
{
    public static readonly ManualCreation Instance = new();
}

public readonly record struct FactId(int Id)
{
    public static implicit operator OptionalFactId(FactId self) => new(self);
}

public readonly record struct OptionalFactId(FactId Id)
{
    public bool HasValue => Id.Id >= 0;
    public static OptionalFactId Null => new(new(-1));
    public static OptionalFactId<T> CreateNull<T>() => OptionalFactId<T>.Null;
}

public readonly record struct FactId<TPayloadType>(FactId Id)
{
    public static implicit operator OptionalFactId<TPayloadType>(FactId<TPayloadType> self) => new(self.Id);
    public static implicit operator FactId(FactId<TPayloadType> self) => self.Id;
    public static implicit operator OptionalFactId(FactId<TPayloadType> self) => new(self.Id);
}

public readonly record struct OptionalFactId<T>(FactId Id)
{
    public bool HasValue => Id.Id >= 0;
    public static OptionalFactId<T> Null => new(new(-1));

    public static implicit operator OptionalFactId(OptionalFactId<T> self) => new(self.Id);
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
    public DateTimeOffset CreatedAt { get; init; }
    public Creation Creation { get; init; }
    public RunId RunId { get; init; }
    public Hash InputDependenciesHash { get; init; }
    public Hash FullContentHash { get; init; }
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

public sealed class FactDbModel
{
    public IFactDependencyHasher<T> GetHasher<T>() => throw new NotImplementedException();
    public IEnumerable<FactId> GetNewFacts() => throw new NotImplementedException();
    public SelectionDefinitionCollection GetProvidedSelections<T>() => throw new NotImplementedException();
}

public sealed class FactDb
{
    public FactAccessor Get(FactId id) => new(this, id);
    public FactAccessor<T> Get<T>(FactId<T> id) => Get(id.Id).As<T>();
    internal T GetTempFactDataRef<T>(FactId<T> id) => throw new NotImplementedException();
    internal CommonFactData GetTempCommonFactDataRef(FactId id) => throw new NotImplementedException();
    public Type GetTypeOfId(FactId id) => throw new NotImplementedException();
    public FactDbModel Model => throw new NotImplementedException();
}

public sealed class SelectionDefinitionCollection : IReadOnlyList<SelectionDefinition>
{
    public SelectionDefinition this[int index] => throw new NotImplementedException();
    public int Count => throw new NotImplementedException();
    public IEnumerator<SelectionDefinition> GetEnumerator()
    {
        throw new NotImplementedException();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}

public sealed class SelectionDefinition
{
    public void GetDependentTypes()
    {
        throw new NotImplementedException();
    }
}

public sealed class DependentTypeCollection
{
}

public static class Functionality
{
    private static Task<IEnumerable<FactId>> InvalidateFacts<TNewFact>(
        TaskExecutionContext context,
        FactDb db,
        IEnumerable<FactId> newFacts)
    {
        // 2. Find facts with the same type that depend on the same set of facts in the db?
        var selections = db.Model.GetProvidedSelections<TNewFact>();
        foreach (var selection in selections)
        {
            var dependentTypes = selections.GetDependentTypes();
        }



        // 3. Get dependents of the updated facts.
        // 4. Pull them from the database.
        // 5. Get previous hash for each (stored in a field)
        // 6. Compute the new hash for each. 
        //    We have the database model that stores the properties that give you the ids.
        //    We just need to pass the new overriden ids in place of old ones in the function 
        //    that computes the hash for that field.
        //    Note that this is not available in the db.
        // 7. Compare old hash to new hash, return the facts that didn't match.
    }

    // Assumes new facts are already in
    // Return invalidated facts
    public static Task<IEnumerable<FactId>> InvalidateFacts(
        TaskExecutionContext context,
        FactDb db)
    {
        // 1. Get dependencies of updated facts
        var newFacts = db.GetNewFacts();
        foreach (var newFact in newFacts)
        {
        }


    }
}
