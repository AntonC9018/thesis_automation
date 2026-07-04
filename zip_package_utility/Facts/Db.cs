using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib.Helper;
using ScheduleLib.Helper.Helper;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;

namespace FactDatabase;

public readonly record struct Hash(string Value)
{
    public Hash(HashCode hashCode) : this("") => throw new NotImplementedException();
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

public readonly record struct RunId(int Id);
public record struct Run
{
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset EndedAt { get; set; }
}

public union Provenance(
    AutomaticProvenance,
    ManualProvenance)
{
}

public sealed record class AutomaticProvenance(
    string? RuleName,
    ProvenanceRuleVersion RuleVersion)
{
}

public sealed record class ManualProvenance()
{
    public static readonly ManualProvenance Instance = new();
}

public readonly record struct FactId(int Id);
public readonly record struct OptionalFactId(FactId Id)
{
    public bool HasValue => Id.Id >= 0;
    public static OptionalFactId Null => new(new(-1));
    public static OptionalFactId<T> CreateNull<T>() => OptionalFactId<T>.Null;
}
public readonly record struct FactId<TPayloadType>(FactId Id);
public readonly record struct OptionalFactId<T>(FactId Id)
{
    public bool HasValue => Id.Id >= 0;
    public static OptionalFactId<T> Null => new(new(-1));
}

public readonly record struct Fact<T>
{
    public readonly CommonFactData Common;
    public readonly T Data;

    public Fact(
        in CommonFactData common,
        T data)
    {
        Common = common;
        Data = data;
    }
}

public readonly record struct CommonFactData
{
    public OptionalFactId SupercededFactId { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public Provenance Provenance { get; init; }
    public RunId RunId { get; init; }
    public Hash InputDependenciesHash { get; init; }
    public Hash FullContentHash { get; init; }
}

// public readonly record struct BasePathImportFact()
// {
//     public required BasePathId BasePathId { get; init; }
// }

// public readonly record struct ImportedDocumentFact
// {
//     public required DocumentId DocumentId { get; init; }
// }

public readonly record struct InputDocumentFact()
{
    public required DocumentId DocumentId { get; init; }
    public required DateTimeOffset DocumentUpdatedAt { get; init; }
    // public required Hash Version { get; init; }
    public required OptionalFactId Source { get; init; } = OptionalFactId.Null;
}

public readonly record struct PdfSplitExecutionFact
{
    public required FactId<InputDocumentFact> SourceFact { get; init; }
    public DocumentId Pdf { get; init; }
}

public record struct SplitImageFact
{
    public required FactId<PdfSplitExecutionFact> Execution { get; init; }

    public required DocumentId OutputImage { get; init; }
    public required int PageNumber { get; init; }
}

public readonly record struct ScannedImageDataExtractionFact
{
    public required FactId<InputDocumentFact> SourceImageFact { get; init; }

    public required DocumentId Image { get; init; }

    public required ThesisDocumentType Type { get; init; }
    public required DocumentLanguage DocumentLanguage { get; init; }
    public required string? StudentName { get; init; }
    public required string? ThesisTitle { get; init; }
    public required OrientationDegrees Orientation { get; init; }
}

public readonly record struct ThesisPdfDataExtractionFact
{
    public required FactId<InputDocumentFact> SourcePdfFact { get; init; }

    public required DocumentId Pdf { get; init; }
    public required TitlePages TitlePages { get; init; }
    public required bool HasDeclarationPage { get; init; }
}

public readonly record struct StudentThesisImportBatchFact
{
}

public readonly record struct StudentThesisImportRowFact
{
    public required FactId<StudentThesisImportBatchFact> SourceId { get; init; }
    public required Name? StudentName { get; init; }
    public required ScheduleLib.Group? Group { get; init; }
    public required Name? TeacherName { get; init; }
    public required OneForEachEnumMemberArray<ThesisNameLanguage, string?> ThesisName { get; init; }
}

public readonly record struct LocalTeacherId(int Id);

public readonly struct StudentThesisAssignmentFact
{
    // Is null when specified manually.
    public required OptionalFactId<StudentThesisImportRowFact> SourceId { get; init; }

    public required LocalThesisId Thesis { get; init; }
    public required LocalStudentId Student { get; init; }
    public required LocalTeacherId Teacher { get; init; }
}

public readonly struct OverridableThesisAssignment
{
    public required OptionalFactId<StudentThesisAssignmentFact> Fact { get; init; }

    // Is either the value from the fact, or the value specified manually.
    public required LocalThesisId EffectiveThesisId { get; init; }
}

public readonly record struct ThesisPdfThesisAssignmentFact
{
    public required FactId<ThesisPdfDataExtractionFact> ThesisPdfData { get; init; }
    public required DocumentId Pdf { get; init; }
    public required OverridableThesisAssignment Thesis { get; init; }
}

public readonly record struct ScannedImageThesisAssignmentFact
{
    public required FactId<ScannedImageDataExtractionFact> ImageData { get; init; }
    public required DocumentId Image { get; init; }
    public required OverridableThesisAssignment Thesis { get; init; }
}

public readonly record struct IncompletePackageFact
{
    public required OverridableThesisAssignment Thesis { get; init; }
    public required OneForEachEnumMemberArray<
        ScannedThesisImageType,
        OptionalFactId<ScannedImageThesisAssignmentFact>> ScannedPages { get; init; }
}

public readonly record struct CompletePackageFact
{
    public required OverridableThesisAssignment Thesis { get; init; }
    public required OneForEachEnumMemberArray<
        ScannedThesisImageType,
        FactId<ScannedImageThesisAssignmentFact>> ScannedPages { get; init; }
    public required DocumentId PackageDocumentId { get; init; }
}

public readonly ref struct FactRef<T>
{
    public readonly ref readonly T Data;
    public readonly ref readonly CommonFactData CommonData;

    public FactRef(
        in CommonFactData commonData,
        in T data)
    {
        CommonData = ref commonData;
        Data = ref data;
    }
}

public readonly struct FactAccessor<T>(FactAccessor _impl)
{
    public FactDb Db => _impl.Db;
    public FactId Id => _impl.Id;
    public ref readonly T Data => ref _impl.Db.GetTempFactDataRef<T>(new(_impl.Id));
    public ref readonly CommonFactData CommonData => ref _impl.CommonData;
    public FactRef<T> GetRef() => new(CommonData, Data);
}

public readonly struct FactAccessor(
    FactDb _db,
    FactId _id)
{
    public FactId Id => _id;
    public FactDb Db => _db;

    public ref readonly CommonFactData CommonData => ref Db.GetTempCommonFactDataRef(_id);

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

public sealed class FactDb
{
    public FactAccessor Get(FactId id) => new(this, id);
    public FactAccessor<T> Get<T>(FactId<T> id) => Get(id.Id).As<T>();
    internal ref readonly T GetTempFactDataRef<T>(FactId<T> id) => throw new NotImplementedException();
    internal ref readonly CommonFactData GetTempCommonFactDataRef(FactId id) => throw new NotImplementedException();
    public Type GetTypeOfId(FactId id) => throw new NotImplementedException();
    public IFactDependencyHasher<T> GetHasher<T>() => throw new NotImplementedException();
    public FactAccessor<T> GetLatest<T>() => throw new NotImplementedException();
    public bool TryGetLatest<T>(out FactAccessor<T> result) => throw new NotImplementedException();
}

// TODO: Need a builder for the implementations of these.
// var builder = new Builder();
// builder.Fact<ConcreteType>(f =>
// {
//     // This must take Expression<Func> in order to facilitate the query that searches DB for dependents
//     // Also when compiling this should be replaced with (in x) => .... to remove the copy
//     f.Dependency<OtherType>(x => (FactId<OtherType>) x.Fact1Id)
//         .PartialHash(
//             // also ref struct with ref field to the data and ref to common data.
//             FactRef<OtherType> otherFact,
//             // ref struct that has a ref field linking to 
//             HashBuilder hashBuilder) =>
//     {
//         hashBuilder.Append(otherFact.Data.A);
//         hashBuilder.Append(otherFact.Data.B);
//         hashBuilder.Append(otherFact.CommonData.RunId);

//         // TODO: Maybe source generate extension properties so this looks like this
//         // hashBuilder.Append(otherFact.A);
//         // hashBuilder.Append(otherFact.B);
//         // hashBuilder.Append(otherFact.RunId);
//     });

//     // Uses full hash
//     f.Dependency(x => x.Fact2Id);

//     f.Dependency(x => x.Fact3Id).PartialHash((a, hash) =>
//     {
//     });
// });
public interface IFactDependencyHasher<T>
{
    public Hash GetHash(
        in Fact<T> fact,
        FactDb db);
}

// TODO: Source generate these
// TODO: Need to have a builder for these.
public interface IFactDependencyResolver<T>
{
    public void Get(
        in Fact<T> fact,
        List<FactId> output);
}

public sealed class ListCache<T>
{
    private List<T>? _list = new();

    public ListCacheScope<T> Get()
    {
        // TODO: Proper impl
        Debug.Assert(_list != null);
        Debug.Assert(_list.IsEmpty);
        return new(this, _list);
    }

    internal void Return(List<T> val)
    {
        Debug.Assert(_list is null);
        val.Clear();
        _list = val;
    }
}

public readonly struct ListCacheScope<T>(
    ListCache<T> _cache,
    List<T> _list) : IDisposable
{
    public List<T> Value => _list;
    public void Dispose()
    {
        _cache.Return(_list);
    }
}

// The default
public sealed class FullHasher<T>(
    IFactDependencyResolver<T> _depResolver,
    ListCache<FactId> _listCache) 

    : IFactDependencyHasher<T>
{
    public Hash GetHash(
        in Fact<T> fact,
        FactDb db)
    {
        using var list = _listCache.Get();
        _depResolver.Get(fact, list.Value);
        var hasher = new HashCode();
        foreach (var dep in list.Value)
        {
            var h = db.Get(dep).CommonData.FullContentHash;
            hasher.Add(h);
        }
        return new(hasher);
    }
}

public static class Functionality
{
    // Assumes new facts are already in
    // Return invalidated facts
    public Task<IEnumerable<FactId>> InvalidateFacts(
        TaskExecutionContext context,
        FactDb db)
    {
        // 1. Get dependencies of updated facts
        // 2. Find facts with the same type that depend on the same set of facts in the db?
        //    How do we determine which facts count as overriden? -- this is the essence of the problem I think. Actually how?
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
}
