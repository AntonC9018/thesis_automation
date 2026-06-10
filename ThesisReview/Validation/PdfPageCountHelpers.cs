using UglyToad.PdfPig;

namespace DocxConversion;

public static class PdfPageCountHelpers
{
    public static int CountPages(Stream pdfStream)
    {
        if (pdfStream.CanSeek)
        {
            pdfStream.Position = 0;
        }

        using var document = PdfDocument.Open(pdfStream);
        return document.NumberOfPages;
    }
}
