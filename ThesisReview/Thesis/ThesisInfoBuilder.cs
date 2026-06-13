using ScheduleLib.Helper;
using SimpleName;
using ThesisReview.Common;
using UniversityModels;

namespace ThesisReview;

public sealed class ThesisInfoBuilder(ThesisInfoBuilderModel model) : IValidate
{
    public static ThesisInfoBuilder Create() => new(new());
    public ThesisInfoBuilderModel Model { get; } = model;
    public void Validate(ref ValidationHelper h)
    {
        var m = Model;
        h.MissingCheck(m.Degree);
        h.MissingCheck(m.Specialty);
        // MissingCheck(m.AttendanceMode);
        h.MissingCheck(m.TeacherQualification);
        h.MissingCheck(m.Group);
        if (m.TeacherName.Any(x => x.Value == null))
        {
            h.AddMissing(nameof(m.TeacherName));
        }
        if (m.StudentName.Any(x => x.Value == null))
        {
            h.AddMissing(nameof(m.StudentName));
        }
        if (m.ThesisName.Any(x => x.Value == null))
        {
            h.AddMissing(nameof(m.ThesisName));
        }
        if (m.StudentGender == Gender.Unspecified)
        {
            h.AddMissing(nameof(m.StudentGender));
        }
        // h.MissingCheck(m.ChapterCount);
        if (m.ChapterCount <= 0 || m.ChapterCount > 5)
        {
            h.AddError(nameof(m.ChapterCount), "Chapter count must be between 1 and 5");
        }
    }
}

public sealed class ThesisInfoBuilderModel
{
    public Language Language { get; set; } = Language.Ro;
    public Degree Degree { get; set; }
    public Specialty Specialty { get; set; }
    public AttendanceMode AttendanceMode { get; set; } = AttendanceMode.Zi;
    public TeacherQualification TeacherQualification { get; set; }
    public OneForEachEnumMemberArray<Language, Name?> TeacherName = new();
    public OneForEachEnumMemberArray<Language, Name?> StudentName = new();
    public OneForEachEnumMemberArray<Language, string?> ThesisName = new();
    public Group Group { get; set; }
    public Gender StudentGender { get; set; } = Gender.Unspecified;
    public int ChapterCount { get; set; }
    public bool HasAppendices { get; set; } = true;
}

public enum Gender
{
    Unspecified = -1,
    Male = 0,
    Female,
}

public readonly record struct Group(string Value)
{
    public bool IsNull => Value is null;
}
public readonly record struct TeacherQualification(string Value)
{
    public bool IsNull => Value is null;
    public static TeacherQualification Doctor => new("doctor în științe, conferențiar universitar");
    public static TeacherQualification Asistent => new("asistent universitar");
}

public static class ThesisInfoBuilderExtensions
{
    extension(ThesisInfoBuilder builder)
    {
        public void Language(Language language)
        {
            builder.Model.Language = language;
        }

        public void Degree(Degree degree)
        {
            builder.Model.Degree = degree;
        }

        public void Specialty(Specialty specialty)
        {
            builder.Model.Specialty = specialty;
        }

        public void AttendanceMode(AttendanceMode mode)
        {
            builder.Model.AttendanceMode = mode;
        }

        public void TeacherQualification(TeacherQualification qualification)
        {
            builder.Model.TeacherQualification = qualification;
        }

        public void TeacherName(Language language, Name name)
        {
            builder.Model.TeacherName[language] = name;
        }

        public void StudentName(Language language, Name name)
        {
            builder.Model.StudentName[language] = name;
        }

        public void Group(Group group)
        {
            builder.Model.Group = group;
        }

        public void ThesisName(Language language, string thesisName)
        {
            builder.Model.ThesisName[language] = thesisName;
        }

        public void ChapterCount(int count)
        {
            builder.Model.ChapterCount = count;
        }

        public void StudentGender(Gender gender)
        {
            builder.Model.StudentGender = gender;
        }

        public void AppendixCount(int count)
        {
            bool hasAppendices = count > 0;
            builder.Model.HasAppendices = hasAppendices;
        }
    }
}

