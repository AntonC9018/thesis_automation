using DocumentDatabase;
using ScheduleLib.Helper;
using ScheduleLib.Parsing;
using ScheduleLib.Theses.Parsing;
using ThesisReview;

namespace FactDatabase.Usage;

// public readonly record struct BasePathImportFact()
// {
//     public required BasePathId BasePathId { get; init; }
// }

// public readonly record struct ImportedDocumentFact
// {
//     public required DocumentId DocumentId { get; init; }
// }

public interface INaturalKey<TKey>
{
    public TKey GetNaturalKey(FactDb db);
}

public sealed class InputDocumentFact : INaturalKey<DocumentId>
{
    public required DocumentId DocumentId { get; init; }

    public required DateTimeOffset DocumentUpdatedAt { get; init; }
    public required Hash Version { get; init; }

    // Self is marked as stale on a reimport anyway so we never need to consider this.
    // UpdatedAt will be rerun from code and self will be recreated.
    public OptionalFactId Source { get; init; } = OptionalFactId.Null;

    public DocumentId GetNaturalKey(FactDb db) => DocumentId;
}

public sealed class PdfSplitExecutionFact
{
    public required FactId<InputDocumentFact> SourceFact { get; init; }
    public required DocumentId Pdf { get; init; }
}

// TODO: 
// Should really somehow store the image hash.
// Should have things that depend on this depend on hash rather than image id.
// Hash should be the natural key of some images / some images should be overwritten by hash.
// THIS IS LOW PRIORITY since the documents will rarely change.
public sealed class SplitImageFact
{
    public required FactId<PdfSplitExecutionFact> Execution { get; init; }

    public required DocumentId OutputImage { get; init; }
    public required int PageNumber { get; init; }
}

public sealed class ScannedImageDataExtractionFact
{
    public required FactId<InputDocumentFact> SourceImageFact { get; init; }

    public required DocumentId Image { get; init; }

    public required ThesisDocumentType Type { get; init; }
    public required DocumentLanguage DocumentLanguage { get; init; }
    public required string? StudentName { get; init; }
    public required string? ThesisTitle { get; init; }
    public required OrientationDegrees Orientation { get; init; }
}

public sealed class ThesisPdfDataExtractionFact
{
    public required FactId<InputDocumentFact> SourcePdfFact { get; init; }

    public required DocumentId Pdf { get; init; }

    public required TitlePages TitlePages { get; init; }
    public required bool HasDeclarationPage { get; init; }
}

public sealed class StudentThesisImportBatchFact
{
    public required Hash ImportedHash { get; init; }
}

public sealed class StudentThesisImportRowFact
{
    public required FactId<StudentThesisImportBatchFact> SourceId { get; init; }
    // public required int RowNumber { get; init; }
    public required Name? StudentName { get; init; }
    public required ScheduleLib.Group? Group { get; init; }
    public required Name? TeacherName { get; init; }
    public required OneForEachEnumMemberArray<ThesisNameLanguage, string?> ThesisName { get; init; }
}

public readonly record struct TeacherId(int Id);

public sealed class StudentThesisAssignmentFact
{
    // Is null when specified manually.
    public required OptionalFactId<StudentThesisImportRowFact> SourceId { get; init; }

    public required ThesisId Thesis { get; init; }
    public required StudentId Student { get; init; }
    public required TeacherId Teacher { get; init; }
}

public readonly struct OverridableThesisAssignment
{
    public required OptionalFactId<StudentThesisAssignmentFact> SourceFact { get; init; }

    // Is either the value from the fact, or the value specified manually.
    public required ThesisId EffectiveThesisId { get; init; }

    public readonly bool IsManual => !SourceFact.HasValue;
}

public sealed class ThesisPdfThesisAssignmentFact
{
    public required FactId<ThesisPdfDataExtractionFact> ThesisPdfData { get; init; }
    public required DocumentId Pdf { get; init; }
    public required OverridableThesisAssignment Thesis { get; init; }
}

public sealed class ScannedImageThesisAssignmentFact
{
    public required FactId<ScannedImageDataExtractionFact> ImageData { get; init; }
    public required DocumentId Image { get; init; }
    public required OverridableThesisAssignment Thesis { get; init; }
}

public sealed class OverridableThesisDocument<TAssignmentFact>
{
    public required OptionalFactId<TAssignmentFact> AssignmentFact { get; init; }
    public required DocumentId EffectiveDocumentId { get; init; }
}

public sealed class CompletePackageFact
{
    public required OverridableThesisAssignment ThesisAssignment { get; init; }
    public required OverridableThesisDocument<ThesisPdfThesisAssignmentFact> ThesisPdf { get; init; }
    public required OneForEachEnumMemberArray<
        ScannedThesisImageType,
        OverridableThesisDocument<ScannedImageThesisAssignmentFact>> ScannedPages { get; init; }
    public required DocumentId PackageDocumentId { get; init; }
}
