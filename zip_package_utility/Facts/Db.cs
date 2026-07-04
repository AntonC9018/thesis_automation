using System.Diagnostics;
using System.Linq.Expressions;
using DocumentDatabase;
using ScheduleLib.Helper;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;

namespace FactDatabase;

public readonly record struct Hash(string Value);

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
    public required LocalThesisId ThesisId { get; init; }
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

public readonly struct FactAccessor<T>(FactAccessor _impl)
{
    public FactDb Db => _impl.Db;
    public FactId Id => _impl.Id;
    public ref readonly T Data => ref _impl.Db.GetTempFactDataRef<T>(new(_impl.Id));
    public ref readonly CommonFactData CommonData => ref _impl.CommonData;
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
}


public interface IPartialHash<TFact>
{
    public Hash GetHash(FactAccessor<TFact> fact);
}

public sealed class FullContentHash<T> : IPartialHash<T>
{
    public Hash GetHash(FactAccessor<T> fact)
    {
        return fact.CommonData.FullContentHash;
    }
}

public static class Functionality
{
}
