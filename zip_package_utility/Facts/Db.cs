using System.Diagnostics;
using System.Linq.Expressions;
using DocumentDatabase;
using ScheduleLib.Helper;
using ScheduleLib.Helper.Expressions;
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

public union Creation(
    AutomaticCreation,
    ManualCreation)
{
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
        in CommonFactData common,
        T data)
    {
        Common = common;
        Data = data;
    }
}

public readonly record struct CommonFactData
{
    public DateTimeOffset CreatedAt { get; init; }
    public Creation Creation { get; init; }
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
    public required Hash Version { get; init; }
    // Self is marked as stale on a reimport anyway so we never need to consider this.
    // UpdatedAt will be rerun from code and self will be recreated.
    public required OptionalFactId Source { get; init; } = OptionalFactId.Null;
}

public readonly record struct PdfSplitExecutionFact
{
    public required FactId<InputDocumentFact> SourceFact { get; init; }
    public required DocumentId Pdf { get; init; }
}

// TODO: 
// Should really somehow store the image hash.
// Should have things that depend on this depend on hash rather than image id.
// Hash should be the natural key of some images / some images should be overwritten by hash.
// THIS IS LOW PRIORITY since the documents will rarely change.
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
    public required Hash ImportedHash { get; init; }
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

public readonly record struct OverridableThesisDocument<TAssignmentFact>
{
    public required OptionalFactId<TAssignmentFact> AssignmentFact { get; init; }
    public required DocumentId EffectiveDocumentId { get; init; }
}

public readonly record struct CompletePackageFact
{
    public required OverridableThesisAssignment ThesisAssignment { get; init; }
    public required OverridableThesisDocument<ThesisPdfThesisAssignmentFact> ThesisPdf { get; init; }
    public required OneForEachEnumMemberArray<
        ScannedThesisImageType,
        OverridableThesisDocument<ScannedImageThesisAssignmentFact>> ScannedPages { get; init; }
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

public sealed class FactTypeCollectionBuilder
{
    public FactTypeBuilder<T> Fact<T>(Action<FactTypeBuilder<T>>? configure = null)
    {
        var builder = new FactTypeBuilder<T>();
        configure?.Invoke(builder);
        return builder;
    }

    public Slot<TKey> DeclareCurrentSelection<TKey>()
    {
        return new();
    }
}

public sealed class FactTypeBuilder<T>
{
    public FactTypeBuilder<T> NaturalKey<TKey>(
        Expression<Func<T, FactDb, TKey>> factory)
    {
        return this;
    }
    public FactTypeBuilder<T> NaturalKey<TKey>(
        Expression<Func<T, TKey>> factory)
    {
        return this;
    }

    public FactHelper<T, TDependency>.DependencyBuilder DependsOn<TDependency>(
        Expression<Func<T, OptionalFactId<TDependency>>> dependencyAccessor)
    {
        return new();
    }
    public FactHelper<T, TDependency>.DependencyBuilder DependsOn<TDependency>(
        Expression<Func<T, FactId<TDependency>>> dependencyAccessor)
    {
        return new();
    }

    public void ProvidesCurrent<TKey>(
        Slot<TKey> slot,
        Expression<Func<T, FactDb, TKey>> factory)
    {
        _ = slot;
        _ = factory;
    }

    public void ProvidesCurrent<TKey>(
        Slot<TKey> slot,
        Expression<Func<T, TKey>> searchKeySelector)
    {
        _ = slot;
        _ = searchKeySelector;
    }

    public void ProvidesCurrentWithNaturalKey<TKey>(
        Slot<TKey> slot)
    {
    }
}

public sealed class Slot<TKey>
{
}

public sealed class FactHelper<TFact, TDependency>
{
    public sealed class DependencyBuilder
    {
        // public FactDependencyBuilder<TFact, TDependency> PartialHash(
        //     // TODO: Maybe have this be an expression as well.
        //     // Expression<Func<TDependency>, FactDb, HashBuilder>
        //     Action<FactRef<TDependency>, FactDb, HashBuilder> appendHash)
        // {
        //     return this;
        // }

        // public FactDependencyBuilder<TFact, TDependency> PartialHash(
        //     Action<FactRef<TDependency>, HashBuilder> appendHash)
        // {
        //     return this;
        // }

        public DependencyBuilder InvalidatedAlways()
        {
            return this;
        }

        public DependencyBuilder InvalidatedWhenAnyFieldChanges()
        {
            return this;
        }

        public DependencyBuilder InvalidatedWhenAnyOfTheseChange<TFields>(
            Expression<Func<TDependency, TFields>> selector)
        {
            return this;
        }

        // Whether it's required is implied via whether it's FactId or OptionalFactId.
        public SlotSelectorBuilder<TKey> ConsumesCurrent<TKey>(Slot<TKey> slot)
        {
            return new();
        }
    }

    public sealed class SlotSelectorBuilder<TKey>
    {
        // This is the default, doesn't need to be called.
        public void MatchingOwnNaturalKey()
        {
        }
        public void Matching(Expression<Func<TFact, TKey>> selector)
        {
        }
        public void Matching(Expression<Func<TFact, FactDb, TKey>> selector)
        {
        }
    }
}

public sealed class HashBuilder
{
    public void Append<T>(T val)
    {
        _ = val;
    }
}

public sealed class FactArrayHelper<
    TFact,
    TDependency,
    TArrayItem,
    TArrayIndex>
{
    public sealed class Data
    {
        public required Expression<Func<TFact, TArrayIndex, TArrayItem>> ItemAccessor { get; init; }
        public required IEnumerable<TArrayIndex> Indices { get; init; }
        public required Expression<Func<TArrayItem, OptionalFactId<TDependency>>> DependencySelector { get; init; }
        public required bool IsRequiredDependency { get; init; }
    }

    // Applies to all items in the array according to index
    private static void ApplyToAll(Data data)
    {
        // Specific case of OneForEachEnumMember
        foreach (var index in data.Indices)
        {
            var boxedIndex = Box.Create(index);
            var thisItemAccessor = data.ItemAccessor.CurrySecondParameter(boxedIndex);
            _ = thisItemAccessor;
            // E.g. make the builders / builder models here and store them.
            // Then when any action is done, it's done for each model.
            // Alternatively, have the system know about arrays to begin with.
        }
    }

    public sealed class DependencyBuilder(Data _data)
    {
        public DependencyBuilder RecreateWhenAnythingChanges()
        {
            ApplyToAll(_data);
            return this;
        }

        public DependencyBuilder RecreateWhenAnyOfTheseChange<TFields>(
            Expression<Func<TDependency, TFields>> selector)
        {
            ApplyToAll(_data);
            return this;
        }

        // Whether it's required is implied via whether it's FactId or OptionalFactId.
        public SlotBuilder<TKey> SelectLatest<TKey>(Slot<TKey> slot)
        {
            ApplyToAll(_data);
            return new(_data);
        }
    }

    public sealed record class ItemContext(
        TFact Fact,
        TArrayItem Item,
        TArrayIndex Index,
        FactDb Db);

    public sealed class SlotBuilder<TKey>(Data _data)
    {
        public void Matching(Expression<Func<ItemContext, TKey>> selector)
        {
            ApplyToAll(_data);
        }
    }
}

public static class BuilderExtensions
{
    // Working around the fact that expression cannot return by reference.
    private static TItem Get<TEnum, TItem>(OneForEachEnumMemberArray<TEnum, TItem> arr, TEnum e)
        where TEnum : struct, Enum
    {
        return arr[e];
    }

    extension<TFact>(FactTypeBuilder<TFact> builder)
    {
        public FactArrayHelper<TFact, TDependency, TItem, TEnum>.DependencyBuilder 
            DependsOnEach<TEnum, TItem, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, TItem>>> arraySelector,
            Expression<Func<TItem, FactId<TDependency>>> factSelector)

            where TEnum : struct, Enum
        {
            Expression<Func<OneForEachEnumMemberArray<TEnum, TItem>, TEnum, TItem>> arrayToItem = 
                (arr, e) => Get(arr, e);

            var factToItem = ExpressionHelper.ReplaceParameter(
                arrayToItem,
                AccessExpression.Create(arraySelector));

            return new(new()
            {
                Indices = new EnumMembers<TEnum>(),
                ItemAccessor = factToItem,
                // cannot assign factSelector, must be normalized to OptionalFactId
                DependencySelector = default!,
                IsRequiredDependency = true,
            });
        }

        public FactArrayHelper<TFact, TDependency, TItem, TEnum>.DependencyBuilder 
            DependsOnEach<TEnum, TItem, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, TItem>>> arraySelector,
            Expression<Func<TItem, OptionalFactId<TDependency>>> factSelector)

            where TEnum : struct, Enum
        {
            return default!;
        }

        public FactArrayHelper<TFact, TDependency, FactId<TDependency>, TEnum>.DependencyBuilder 
            DependsOnEach<TEnum, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, FactId<TDependency>>>> arraySelector)

            where TEnum : struct, Enum
        {
            return new(new()
            {
                Indices = new EnumMembers<TEnum>(),
                ItemAccessor = default!,
                // cannot assign factSelector, must be normalized to OptionalFactId
                DependencySelector = item => item,
                IsRequiredDependency = true,
            });
        }

        public FactArrayHelper<TFact, TDependency, OptionalFactId<TDependency>, TEnum>.DependencyBuilder
            DependsOnEach<TEnum, TDependency>(

            Expression<Func<TFact, OneForEachEnumMemberArray<TEnum, OptionalFactId<TDependency>>>> arraySelector)

            where TEnum : struct, Enum
        {
            return new(new()
            {
                Indices = new EnumMembers<TEnum>(),
                ItemAccessor = default!,
                DependencySelector = item => item,
                IsRequiredDependency = false,
            });
        }
    }
}

public readonly record struct ThesisDocumentSlot(
    LocalThesisId Thesis,
    ScannedThesisImageType Type);

public static class BuilderUsage
{
    public static FactHelper<TFact, StudentThesisAssignmentFact>.DependencyBuilder OverridableThesis<TFact>(
        this FactTypeBuilder<TFact> f,
        Slot<LocalThesisId> thesisAssignmentSlot,
        Expression<Func<TFact, OverridableThesisAssignment>> selector)
    {
        Expression<Func<TFact, OptionalFactId<StudentThesisAssignmentFact>> factSelector = default!;
        Expression<Func<TFact, LocalThesisId>> effectiveThesisSelector = default!;

        var dep = f
            .DependsOn(factSelector);

        dep
            .ConsumesCurrent(thesisAssignmentSlot)
            .Matching(effectiveThesisSelector);

        f.ProvidesCurrent(thesisAssignmentSlot, effectiveThesisSelector);
        return dep;
    }

    private static ScannedThesisImageType MapDocumentSlot(
        FactAccessor<ScannedImageDataExtractionFact> fact)
    {
        ref readonly var d = ref fact.Data;
        return (d.Type, d.DocumentLanguage) switch
        {
            (ThesisDocumentType.Aviz, _) => ScannedThesisImageType.Aviz,
            (ThesisDocumentType.Formular, _) => ScannedThesisImageType.Formular,
            (ThesisDocumentType.Declaration, _) => ScannedThesisImageType.Declaration,
            (ThesisDocumentType.TitlePage, DocumentLanguage.Ru) => ScannedThesisImageType.TitlePageRu,
            (ThesisDocumentType.TitlePage, DocumentLanguage.Ro) => ScannedThesisImageType.TitlePageRo,
            _ => throw new NotSupportedException(),
        };
    }

    public static void Test()
    {
        var builder = new FactTypeCollectionBuilder();

        var scannedImage = builder.DeclareCurrentSelection<DocumentId>();
        var scannedPage = builder.DeclareCurrentSelection<ThesisDocumentSlot>();
        var scannedPdf = builder.DeclareCurrentSelection<DocumentId>();
        var thesisPdf = builder.DeclareCurrentSelection<DocumentId>();
        var thesisAssignment = builder.DeclareCurrentSelection<LocalThesisId>();

        var inputDocument = builder.Fact<InputDocumentFact>(f =>
        {
            f.NaturalKey(x => x.DocumentId);

            f.ProvidesCurrentWithNaturalKey(scannedImage);
            f.ProvidesCurrentWithNaturalKey(thesisPdf);
        });
        _ = inputDocument;


        builder.Fact<ScannedImageDataExtractionFact>(f =>
        {
            f.NaturalKey(x => x.Image);
            f.DependsOn(x => x.SourceImageFact)
                .InvalidatedWhenAnyFieldChanges()
                .ConsumesCurrent(scannedImage)
                .MatchingOwnNaturalKey();
        });
        builder.Fact<ScannedImageThesisAssignmentFact>(f =>
        {
            f.NaturalKey(x => x.Image);

            f.DependsOn(x => x.ImageData)
                .InvalidatedWhenAnyOfTheseChange(x => new 
                {
                    x.StudentName, 
                    x.ThesisTitle,
                })
                .ConsumesCurrent(scannedImage)
                .MatchingOwnNaturalKey();

            f.ProvidesCurrent(thesisAssignment, x => x.Thesis.EffectiveThesisId);
            f.ProvidesCurrent(scannedPage, (x, db) => new(
                x.Thesis.EffectiveThesisId,
                // Functions need to get registered somehow.
                // And have their mapping duplicated in SQL if this is going to be used.
                // Holy this is such a headache.
                // I HAVE to look for alternatives, this is not sustainable.
                MapDocumentSlot(db.Get(x.ImageData))));

            f.OverridableThesis(thesisAssignment, x => x.Thesis);
        });

        builder.Fact<ThesisPdfDataExtractionFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);

            f.DependsOn(x => x.SourcePdfFact)
                .InvalidatedWhenAnyOfTheseChange(x => x.Version)
                .ConsumesCurrent(thesisPdf)
                .MatchingOwnNaturalKey();
        });

        builder.Fact<ThesisPdfThesisAssignmentFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);

            f.DependsOn(x => x.ThesisPdfData)
                .InvalidatedWhenAnyOfTheseChange(x => new
                {
                    x.TitlePages,
                })
                .ConsumesCurrent(thesisPdf)
                .MatchingOwnNaturalKey();

            f.OverridableThesis(thesisAssignment, x => x.Thesis);
        });

        builder.Fact<CompletePackageFact>(f =>
        {
            f.NaturalKey(x => x.ThesisAssignment.EffectiveThesisId);

            f.DependsOnEach(x => x.ScannedPages, item => item.AssignmentFact)
                .RecreateWhenAnyOfTheseChange(x => x.Image)
                .SelectLatest(scannedPage)
                .Matching(c => new(c.Fact.ThesisAssignment.EffectiveThesisId, c.Index));

            f.DependsOn(x => x.ThesisPdf.AssignmentFact)
                .InvalidatedWhenAnyOfTheseChange(x => x.Pdf)
                // This code is duplicated, we want a helper here.
                .ConsumesCurrent(thesisAssignment)
                .Matching(x => x.ThesisAssignment.EffectiveThesisId);

            // Strictly speaking, this just needs document recreation.
            f.OverridableThesis(thesisAssignment, x => x.ThesisAssignment);
        });

        builder.Fact<PdfSplitExecutionFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);
            f.DependsOn(x => x.SourceFact)
                .InvalidatedWhenAnyFieldChanges()
                .ConsumesCurrent(thesisPdf)
                .MatchingOwnNaturalKey();
        });

        // This one needs more thought. It's not clear how this is going to be invalidated.
        // We have no way of checking, so invalidate always?
        builder.Fact<SplitImageFact>(f =>
        {
            // This seems useless?
            // f.NaturalKey((x, db) => new
            // {
            //     x.PageNumber,
            //     // NOTE: Cannot have ref at any point in an expression.... this is so dumb
            //     // If we generate extension properties for all of these and make our compiler
            //     // be able translate them to sql, we'll be fine.
            //     // TODO: Search if this is possible to do.
            //     db.Get(x.Execution).Data.Pdf,
            // });

            // f.DependsOn(x => x.Execution)
            //     .RecreateAlways()
            //     .SelectFromSlot(scannedPdfSlot)
            //     .Matching((x, db) => db.Get(x.Execution).Data.Pdf);

            f.ProvidesCurrent(scannedImage, x => x.OutputImage);
        });

        builder.Fact<PdfSplitExecutionFact>(f =>
        {
            f.NaturalKey(x => x.Pdf);
            f.DependsOn(x => x.SourceFact)
                .InvalidatedWhenAnyOfTheseChange(x => x.Version)
                .ConsumesCurrent(scannedPdf);
        });

        builder.Fact<StudentThesisImportBatchFact>(f =>
        {
            f.NaturalKey(x => x.ImportedHash);
        });

        builder.Fact<StudentThesisAssignmentFact>(f =>
        {
            f.NaturalKey(x => x.Thesis);

            // This should be the default
            f.DependsOn(x => x.SourceId)
                .InvalidatedAlways();

            f.ProvidesCurrent(thesisAssignment, x => x.Thesis);
        });
    }
}

// TODO: Need a builder for the implementations of these.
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
