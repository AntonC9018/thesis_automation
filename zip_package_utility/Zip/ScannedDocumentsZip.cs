using System.Diagnostics;
using DocumentDatabase;
using ScheduleLib.Helper;

namespace ThesisReview;

public enum ScannedThesisImageType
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
    public required OneForEachEnumMemberArray<ScannedThesisImageType, List<ClassifiedPageInfo>> Buckets { get; init; }

    public bool HasRussianOriginalTitlePage(LocalStudent student)
    {
        if (student.CyrillicAliases.Count > 0)
        {
            return true;
        }

        var russianPage = OriginalTitlePages[WrittenThesisLanguage.Ru];
        return russianPage != null;
    }

    public IReadOnlyList<ClassifiedPageInfo> GetPages(ScannedThesisImageType bucket)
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

    private static OneForEachEnumMemberArray<ScannedThesisImageType, List<ClassifiedPageInfo>> CreateBuckets()
    {
        var buckets = OneForEach.Enum<ScannedThesisImageType>().CreateArray<List<ClassifiedPageInfo>>();
        foreach (var b in buckets)
        {
            b.Value = [];
        }
        return buckets;
    }

    public static bool TryMapBucket(
        ExtractedThesisDocumentInfo info,
        out ScannedThesisImageType bucket)
    {
        switch (info.Type)
        {
            case ThesisDocumentType.TitlePage:
            {
                bucket = info.DocumentLanguage == DocumentLanguage.Ru
                    ? ScannedThesisImageType.TitlePageRu
                    : ScannedThesisImageType.TitlePageRo;
                return true;
            }
            case ThesisDocumentType.Declaration:
            {
                bucket = ScannedThesisImageType.Declaration;
                return true;
            }
            case ThesisDocumentType.Aviz:
            {
                bucket = ScannedThesisImageType.Aviz;
                return true;
            }
            case ThesisDocumentType.Formular:
            {
                bucket = ScannedThesisImageType.Formular;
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
