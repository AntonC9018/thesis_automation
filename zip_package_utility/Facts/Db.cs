using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib.Helper;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;

namespace FactDatabase;

public readonly record struct Hash(string Value);

public readonly record struct FactId(int Id);
public readonly record struct OptionalFactId(FactId Id)
{
    public bool HasValue => Id.Id >= 0;
    public static OptionalFactId Null => new(new(-1));
}
public readonly record struct FactId<TPayloadType>(FactId Id);

public readonly record struct Fact
{
    public DateTimeOffset CreatedAt { get; init; }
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
    public required FactId<InputDocumentFact> SourcePdfId { get; init; }
}

public record struct SplitImageFact
{
    public required FactId<PdfSplitExecutionFact> ExecutionId { get; init; }
    public required DocumentId OutputImageId { get; init; }
    public required int PageNumber { get; init; }
}

public enum ProvenanceType
{
    ManualOverride,
    Automatic,
}

public readonly record struct ScannedImageDataExtractionFact
{
    public required FactId<InputDocumentFact> SourceImageId { get; init; }

    public required ProvenanceType ProvenanceType { get; init; }

    public required ThesisDocumentType Type { get; init; }
    public required DocumentLanguage DocumentLanguage { get; init; }
    public required string? StudentName { get; init; }
    public required string? ThesisTitle { get; init; }
    public required OrientationDegrees Orientation { get; init; }
}

public readonly record struct ThesisPdfDataExtractionFact
{
    public required FactId<InputDocumentFact> SourcePdfId { get; init; }
    public required ProvenanceType ProvenanceType { get; init; }
    public required TitlePages TitlePages { get; init; }
    public required bool HasDeclarationPage { get; init; }
}

public readonly record struct StudentThesisImportBatchFact
{
    public required Hash Version { get; init; }
}

public readonly record struct StudentThesisImportRowFact
{
    public required FactId<StudentThesisImportBatchFact> SourceId { get; init; }
}

public readonly record struct ImportedStudentFact
{
    public required FactId<StudentThesisImportRowFact> SourceId { get; init; }
    public required ProvenanceType ProvenanceType { get; init; }
    public required Name? Name { get; init; }
    public required ScheduleLib.Group? Group { get; init; }
}

// To get the student, we go back the source 
// -> find student import fact 
// -> find import assignment for it
// -> .StudentId
// Is this even reasonable? I guess storing this in the db is fine, 
// but not in memory. Or maybe denormalizing some stuff like the ids is ok as well.
public readonly record struct ThesisImportFact
{
    public required FactId<StudentThesisImportRowFact> SourceId { get; init; }
    public required ProvenanceType ProvenanceType { get; init; }
    public required OneForEachEnumMemberArray<ThesisNameLanguage, string?> ThesisName { get; init; }
}

public readonly record struct StudentImportStudentAssignmentFact()
{
    // public required LinkAssignmentFact<StudentImportFact, LocalStudentId> Impl { get; init; }
    public required FactId<ImportedStudentFact> SourceId { get; init; }
    public required ProvenanceType ProvenanceType { get; init; }
    public required LocalStudentId StudentId { get; init; }
}

public readonly record struct ThesisImportThesisAssignmentFact
{
    public required FactId<ThesisImportFact> SourceId { get; init; }
    public required ProvenanceType ProvenanceType { get; init; }
    public required LocalThesisId ThesisId { get; init; }
}

public readonly record struct ThesisPdfThesisAssignmentFact
{
    public required FactId<ThesisPdfDataExtractionFact> ThesisPdfData { get; init; }
    // Should this depend on the fact? Or the thesis id itself?
    // How would we ever map it to this? And not the student / thesis?
    public required FactId<ThesisImportThesisAssignmentFact> Thesis { get; init; }
}

public readonly record struct ScannedImageThesisAssignmentFact
{
    public required FactId<ScannedImageDataExtractionFact> ImageData { get; init; }
    public required FactId<ThesisImportThesisAssignmentFact> Thesis { get; init; }
}

public readonly record struct ZipPackageContentFact
{
    public required FactId<ThesisImportThesisAssignmentFact> Thesis { get; init; }
    public required OneForEachEnumMemberArray<
        ScannedThesisImageType,
        FactId<ScannedImageThesisAssignmentFact>> ScannedPages { get; init; }
    public required DocumentId PackageDocumentId { get; init; }

    public DocumentId GetScannedImage(
        FactDb db,
        ScannedThesisImageType type)
    {
        var assignment = db.Get(ScannedPages[type]);
        var imageData = db.Get(assignment.Data.ImageData);
        var inputImage = db.Get(imageData.Data.SourceImageId);
        var imageId = inputImage.Data.DocumentId;
        return imageId;
    }
}

// Won't be an enum, it's unmaintainable
// public enum FactType
// {
//     InputDocument,
//     PdfSplitResult,
//     SplitImage,
// }

public readonly struct FactAccessor<T>(FactAccessor _impl)
{
    public ref readonly T Data => ref _impl.Db.GetFactDataRef<T>(new(_impl.Id));
}

public readonly struct FactAccessor(
    FactDb _db,
    FactId _id)
{
    public FactId Id => _id;
    internal FactDb Db => _db;

    public FactAccessor<T> As<T>()
    {
        Debug.Assert(_db.GetTypeOfId(_id) == typeof(T));
        return new(this);
    }
}

public sealed class FactDb
{
    public FactAccessor Get(FactId id) => new(this, id);
    public FactAccessor<T> Get<T>(FactId<T> id) => Get(id.Id).As<T>();
    internal ref readonly T GetFactDataRef<T>(FactId<T> id) => throw new NotImplementedException();
    public Type GetTypeOfId(FactId id) => throw new NotImplementedException();
}

