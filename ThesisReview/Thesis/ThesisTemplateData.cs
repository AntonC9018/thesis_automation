using UniversityModels;

namespace ThesisReview;

internal static class ThesisTemplateData
{
    public static string GetSpecialtyCode(ThesisInfoBuilderModel thesis)
    {
        if (thesis.Degree == Degree.Licenta)
        {
            if (thesis.Specialty == Specialty.DesignJocurilor)
            {
                return "0211.7";
            }
            if (thesis.Specialty == Specialty.Informatica)
            {
                return "0613.4";
            }
            if (thesis.Specialty == Specialty.InformaticaAplicata)
            {
                return "0613.5";
            }
            if (thesis.Specialty == Specialty.InformaticaStiinteEducatiei)
            {
                return "0114.2";
            }
        }
        else if (thesis.Degree == Degree.Master)
        {
            if (thesis.Specialty == Specialty.InformaticaAplicata)
            {
                return "";
            }
        }
        throw new NotSupportedException(thesis.Degree.Value);
    }
}

