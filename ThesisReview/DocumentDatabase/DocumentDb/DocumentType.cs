using ScheduleLib.Helper;

namespace DocumentDatabase;

public enum DocumentType
{
    None = -1,
    ScannedPdf,
    ScannedImage,
    ThesisPdf,
    Aviz,
    Formular,
    AntiplagiatReport,
    ScannedDocumentPackage,
}

public enum BasePathTag
{
    None = -1,
    ScannedPdf = DocumentType.ScannedPdf,
    ScannedImage = DocumentType.ScannedImage,
    ThesisPdf = DocumentType.ThesisPdf,
    Aviz = DocumentType.Aviz,
    Formular = DocumentType.Formular,
    AntiplagiatReports = DocumentType.AntiplagiatReport,
    ZipPackage = DocumentType.ScannedDocumentPackage,
    Reserved1,
    AfterDocumentType = Reserved1,
    Reserved2,
    Reserved3,
    Reserved4,
    Reserved5,
    Reserved6,
    Reserved7,
    Reserved8,
    Reserved9,
    Reserved10,
    Reserved11,
    Reserved12,
    Reserved13,
    Reserved14,
    Reserved15,
    Reserved16,
    Mixed,
    Service,
    Temp,
}

public static class DocumentTypeHelper
{
    public static BasePathTag AsBasePathTag(this DocumentType dt)
    {
        return (BasePathTag) dt;
    }

    public static EnumBitArray<BasePathTag> PossibleBasePathTags(this EnumBitArray<DocumentType> dt)
    {
        var ret = new EnumBitArray<BasePathTag>();
        if (dt.IsEmpty)
        {
            return ret;
        }
        ret = ret.UnionWith(new(dt.AsUnsized()));
        ret.Set(BasePathTag.Mixed);
        return ret;
    }

    public static EnumBitArray<DocumentType> PossibleDocumentTypes(this BasePathTag tag)
    {
        var ret = new EnumBitArray<DocumentType>();
        if (tag == BasePathTag.None)
        {
            return ret;
        }
        if (tag >= 0 && tag < BasePathTag.AfterDocumentType)
        {
            ret.Set((DocumentType) tag);
        }
        else if (tag == BasePathTag.Mixed)
        {
            ret = EnumBitArray<DocumentType>.AllSet;
        }
        return ret;
    }
}
