using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib.Helper;

namespace ThesisReview;

public enum ScannedThesisDocumentType
{
    TitlePageRo,
    TitlePageRu,
    Declaration,
    Aviz,
    Formular,
}

public sealed class ScannedThesisDocumentsPackage
{
    public required PackageId PackageId { get; init; }
    public required LocalThesisId ThesisId { get; init; }
    public required DocumentId OriginalThesisPdfId { get; init; }
    public required TitlePages OriginalTitlePages { get; init; }
    public required OneForEachEnumMemberArray<ScannedThesisDocumentType, List<ClassifiedPageInfo>> Buckets { get; init; }

    public bool HasRussianOriginalTitlePage(LocalStudent student)
    {
        if (student.CyrillicAliases.Count > 0)
        {
            return true;
        }

        var russianPage = OriginalTitlePages[WrittenThesisLanguage.Ru];
        return russianPage != null;
    }

    public IReadOnlyList<ClassifiedPageInfo> GetPages(ScannedThesisDocumentType bucket)
    {
        return Buckets[bucket]
            .OrderBy(x => x.ImageId.Value)
            .ToArray();
    }

    public IEnumerable<DocumentId> GetAllPackageImageIds()
    {
        foreach (var bucket in Buckets)
        {
            foreach (var page in bucket.Value)
            {
                yield return page.ImageId;
            }
        }
    }

    private static OneForEachEnumMemberArray<ScannedThesisDocumentType, List<ClassifiedPageInfo>> CreateBuckets()
    {
        var buckets = OneForEach.Enum<ScannedThesisDocumentType>().CreateArray<List<ClassifiedPageInfo>>();
        foreach (var b in buckets)
        {
            b.Value = [];
        }
        return buckets;
    }

    public static bool TryMapBucket(
        ExtractedThesisDocumentInfo info,
        out ScannedThesisDocumentType bucket)
    {
        switch (info.Type)
        {
            case ThesisDocumentType.TitlePage:
            {
                bucket = info.DocumentLanguage == DocumentLanguage.Ru
                    ? ScannedThesisDocumentType.TitlePageRu
                    : ScannedThesisDocumentType.TitlePageRo;
                return true;
            }
            case ThesisDocumentType.Declaration:
            {
                bucket = ScannedThesisDocumentType.Declaration;
                return true;
            }
            case ThesisDocumentType.Aviz:
            {
                bucket = ScannedThesisDocumentType.Aviz;
                return true;
            }
            case ThesisDocumentType.Formular:
            {
                bucket = ScannedThesisDocumentType.Formular;
                return true;
            }
            default:
            {
                bucket = default;
                return false;
            }
        }
    }
}
