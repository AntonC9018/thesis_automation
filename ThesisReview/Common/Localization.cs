using ScheduleLib.Helper;
using UniversityModels;

namespace ThesisReview.Common;

public static class Localization
{
    public static LocalizationProvider BuildProvider()
    {
        var b = OneForEach.Enum<Language>().Builder<ILocalizationMap>();
        b.Set(Language.Ro, new RoMap());

        {
            var ru = new LocalizationMap();
            ru.SpecialtyMap.Add(Specialty.DesignJocurilor, "Гейм Дизайн");
            ru.SpecialtyMap.Add(Specialty.Informatica, "Информатика");
            ru.SpecialtyMap.Add(Specialty.InformaticaAplicata, "Прикладная Информатика");
            ru.TeacherQualificationMap.Add(TeacherQualification.Asistent, "ассистент университета");
            ru.TeacherQualificationMap.Add(TeacherQualification.Doctor, "доктор");
            ru.AddThesisType(Degree.Licenta, x =>
            {
                x.Set(Case.Genitive, "бакалаврской диссертации");
                x.Set(Case.Nominative, "бакалаврская диссертация");
            });
            ru.AddThesisType(Degree.Master, x =>
            {
                x.Set(Case.Genitive, "магистерской диссертации");
                x.Set(Case.Nominative, "магистерская диссертация");
            });
            b.Set(Language.Ru, ru);
        }
        var maps = b.Build();
        return new(maps);
    }
}

public sealed class LocalizationProvider
{
    private readonly OneForEachEnumMemberArray<Language, ILocalizationMap> _maps;
    public LocalizationProvider(OneForEachEnumMemberArray<Language, ILocalizationMap> maps)
    {
        _maps = maps;
    }

    public ILocalizationMap Get(Language language)
    {
        return _maps[language];
    }
}

// Maybe do later
public enum Case
{
    Nominative,
    Genitive,
}

public interface ILocalizationMap
{
    public string MapSpecialty(Specialty specialty);
    public string MapThesisType(Degree degree, Case case_);
    public string MapTeacherQualification(TeacherQualification qualification);
}

public sealed class LocalizationMap : ILocalizationMap
{
    public Dictionary<Specialty, string> SpecialtyMap { get; } = new();
    public Dictionary<Degree, OneForEachEnumMemberArray<Case, string>> ThesisTypeMap { get; } = new();
    public Dictionary<TeacherQualification, string> TeacherQualificationMap { get; } = new();

    public void AddThesisType(
        Degree degree,
        Action<OneForEachEnumMemberArrayBuilder<Case, string>> configure)
    {
        var b = OneForEach.Enum<Case>().Builder<string>();
        configure(b);
        var x = b.Build();
        ThesisTypeMap.Add(degree, x);
    }

    public string MapSpecialty(Specialty specialty)
    {
        if (SpecialtyMap.TryGetValue(specialty, out var ret))
        {
            return ret;
        }
        return specialty.Value;
    }

    public string MapThesisType(Degree degree, Case case_)
    {
        if (ThesisTypeMap.TryGetValue(degree, out var x))
        {
            return x[case_];
        }
        return degree.Value;
    }

    public string MapTeacherQualification(TeacherQualification qualification)
    {
        if (TeacherQualificationMap.TryGetValue(qualification, out var ret))
        {
            return ret;
        }
        return qualification.Value;
    }
}

public sealed class RoMap : ILocalizationMap
{
    public string MapSpecialty(Specialty specialty) => specialty.Value;
    public string MapThesisType(Degree degree, Case case_)
    {
        switch (case_)
        {
            case Case.Genitive:
            {
                return MapThesisTypeGenitive(degree);
            }
            case Case.Nominative:
            {
                return MapThesisTypeNominative(degree);
            }
            default:
            {
                throw new NotSupportedException(case_.ToString());
            }
        }
    }

    public string MapThesisTypeGenitive(Degree degree)
    {
        if (degree == Degree.Licenta)
        {
            return "tezei de licență";
        }
        if (degree == Degree.Master)
        {
            return "tezei de master";
        }
        throw new NotSupportedException(degree.Value);
    }

    public string MapThesisTypeNominative(Degree degree)
    {
        if (degree == Degree.Licenta)
        {
            return "teză de licență";
        }
        if (degree == Degree.Master)
        {
            return "teză de master";
        }
        throw new NotSupportedException(degree.Value);
    }

    public string MapTeacherQualification(TeacherQualification qualification) => qualification.Value;
}
