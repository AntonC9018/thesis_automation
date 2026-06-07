using DocxConversion;
using ScheduleLib.Helper;
using SimpleName;
using System.Globalization;
using System.Text;
using ScheduleLib;
using UniversityModels;

namespace Aviz;

public static class FormularRenderExtensions
{
    extension(FormularBuilder builder)
    {
        public async Task Render(Config config, CancellationToken cancellationToken)
        {
            builder.ValidateAndThrow();

            var model = builder.Model;
            var thesis = model.Thesis;
            var fileName = GetOutputFileName(config, model);
            if (Path.GetDirectoryName(fileName) is { } dirName)
            {
                Directory.CreateDirectory(dirName);
            }

            string ReviewCheckbox(OriginalityReviewMode mode, int id)
            {
                return CheckboxXml(
                    model.ReviewModes.IsSet(mode),
                    id: id);
            }

            string OriginalityCheckbox(OriginalityResolution mode, int id)
            {
                return CheckboxXml(
                    model.OriginalityResolution == mode,
                    id: id);
            }

            var map = config.Localization.Get(model.Language);
            var report = model.OriginalityReport;
            var renderModel = new FormularTemplateDataModel
            {
                DegreeType = MapDegreeType(thesis.Degree),
                SpecialtyCode = ThesisTemplateData.GetSpecialtyCode(thesis),
                Specialty = map.MapSpecialty(thesis.Specialty),
                Group = thesis.Group.Value,
                StudentName = Name(thesis.StudentName, model.Language),
                ThesisName = ThesisName(thesis, model.Language),
                TeacherName = Name(thesis.TeacherName, model.Language),
                TeacherQualification = map.MapTeacherQualification(thesis.TeacherQualification),
                ReportDate = Format(report.ReportDate),
                InternalRegistrationNumber = Format(report.InternalRegistrationNumber),
                ReportDocumentId = Format(report.DocumentId),
                SimilarityCoefficient1Initial = Format(report.SimilarityCoefficient1.InitialValue),
                SimilarityCoefficient1Final = Format(report.SimilarityCoefficient1.FinalValue),
                SimilarityCoefficient2Initial = Format(report.SimilarityCoefficient2.InitialValue),
                SimilarityCoefficient2Final = Format(report.SimilarityCoefficient2.FinalValue),
                CitCoefficientInitial = Format(report.CitCoefficient.InitialValue),
                CitCoefficientFinal = Format(report.CitCoefficient.FinalValue),
                ForeignAlphabetCharacterWarnings = Format(report.TechnicalWarnings[TechnicalWarningType.ForeignAlphabetCharacters]),
                ExtensionWarnings = Format(report.TechnicalWarnings[TechnicalWarningType.Extensions]),
                MicroSpaceWarnings = Format(report.TechnicalWarnings[TechnicalWarningType.MicroSpaces]),
                WhiteCharacterWarnings = Format(report.TechnicalWarnings[TechnicalWarningType.WhiteCharacters]),
                OtherWarnings = Format(report.TechnicalWarnings[TechnicalWarningType.Other]),
                TechnicalWarningsSummary = Format(report.TechnicalWarnings.Span),
                IndividualAnalysisCheckbox = ReviewCheckbox(OriginalityReviewMode.IndividualAnalysis, id: 2091611384),
                CollegialReviewCheckbox = ReviewCheckbox(OriginalityReviewMode.CollegialReview, id: 523684306),
                ResolutionAcceptableCheckbox = OriginalityCheckbox(OriginalityResolution.Acceptable, id: 474421048),
                ResolutionRemediationCheckbox = OriginalityCheckbox(OriginalityResolution.RemediationRequired, id: 249794730),
                ResolutionDeepReviewCheckbox = OriginalityCheckbox(OriginalityResolution.DeepReviewRequired, id: 953247987),
                ResolutionRejectCheckbox = OriginalityCheckbox(OriginalityResolution.RejectOrEthics, id: 1570811577),
            };

            // TODO: Add a flag for this?
            if (File.Exists(fileName))
            {
                return;
                // File.Delete(fileName);
            }

            await DocxConversionApi.ProcessTemplate(
                outputFile: fileName,
                templatePath: "data/formular.docx",
                model: renderModel,
                cancellationToken: cancellationToken,
                openInExplorer: config.OpenInExplorer);

            cancellationToken.ThrowIfCancellationRequested();
            // TODO: this should be done for each after / record the errors + remove the files
            WordPageCountChecker.EnsureSinglePage(fileName);
        }
    }

    private static string GetOutputFileName(Config config, FormularBuilderModel model)
    {
        return config.FormularNamingFunc(model);
    }

    private static string MapDegreeType(Degree degree)
    {
        return degree.Value;
    }

    private static string Name(
        OneForEachEnumMemberArray<Language, Name?> names,
        Language language)
    {
        var name = names[language]!;
        return name.ToString(new()
        {
            IncludePatronymic = false,
        });
    }

    private static string ThesisName(ThesisInfoBuilderModel thesis, Language language)
    {
        var thesisName = thesis.ThesisName[language]!;
        return thesisName;
    }

    private static string Format(DateOnly? value)
    {
        return value?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";
    }

    private static string Format(int? value)
    {
        return value?.ToString(CultureInfo.InvariantCulture) ?? "";
    }

    private static string Format(string? value)
    {
        return value ?? "";
    }

    private static readonly OneForEachEnumMemberArray<TechnicalWarningType, string> WarningLabels =
        OneForEach.Enum<TechnicalWarningType>().Builder<string>()
            .Set(TechnicalWarningType.WhiteCharacters, "caractere albe")
            .Set(TechnicalWarningType.Extensions, "extinderi")
            .Set(TechnicalWarningType.Other, "altele")
            .Set(TechnicalWarningType.MicroSpaces, "micro-spații")
            .Set(TechnicalWarningType.ForeignAlphabetCharacters, "caractere din alte alfabete")
            .Build();

    private static string Format(OneForEachEnumMemberSpan<TechnicalWarningType, int> warnings)
    {
        var sb = new StringBuilder();
        {
            var lb = new ListStringBuilder(sb, " / ");
            foreach (var x in WarningLabels)
            {
                lb.Append(x.Value);
            }
        }
        sb.Append(": ");
        {
            var lb = new ListStringBuilder(sb, " / ");
            foreach (var x in warnings)
            {
                lb.Append(Format(x.Value));
            }
        }
        return sb.ToString();
    }

    private static string CheckboxXml(bool isChecked, int id)
    {
        var checkedValue = isChecked ? "1" : "0";
        var glyph = isChecked ? "☒" : "☐";

        return $"""
               ||</w:t></w:r>
               <w:sdt>
               <w:sdtPr>
               <w:rPr><w:rFonts w:ascii="MS Gothic" w:hAnsi="MS Gothic" w:eastAsia="MS Gothic" w:cs="MS Gothic"/></w:rPr>
               <w:id w:val="{id}"/>
               <w14:checkbox>
               <w14:checked w14:val="{checkedValue}"/>
               <w14:checkedState w14:val="2612" w14:font="MS Gothic"/>
               <w14:uncheckedState w14:val="2610" w14:font="MS Gothic"/>
               </w14:checkbox>
               </w:sdtPr>
               <w:sdtContent>
               <w:r><w:rPr><w:rFonts w:ascii="MS Gothic" w:hAnsi="MS Gothic" w:eastAsia="MS Gothic" w:cs="MS Gothic"/></w:rPr>
               <w:t>{glyph}</w:t>
               </w:r>
               </w:sdtContent>
               </w:sdt>
               <w:r><w:t>||
               """;
    }
}

public sealed class FormularTemplateDataModel
{
    public required string DegreeType { get; set; }
    public required string SpecialtyCode { get; set; }
    public required string Specialty { get; set; }
    public required string Group { get; set; }
    public required string StudentName { get; set; }
    public required string ThesisName { get; set; }
    public required string TeacherName { get; set; }
    public required string TeacherQualification { get; set; }
    public required string ReportDate { get; set; }
    public required string InternalRegistrationNumber { get; set; }
    public required string ReportDocumentId { get; set; }
    public required string SimilarityCoefficient1Initial { get; set; }
    public required string SimilarityCoefficient1Final { get; set; }
    public required string SimilarityCoefficient2Initial { get; set; }
    public required string SimilarityCoefficient2Final { get; set; }
    public required string CitCoefficientInitial { get; set; }
    public required string CitCoefficientFinal { get; set; }
    public required string ForeignAlphabetCharacterWarnings { get; set; }
    public required string ExtensionWarnings { get; set; }
    public required string MicroSpaceWarnings { get; set; }
    public required string WhiteCharacterWarnings { get; set; }
    public required string OtherWarnings { get; set; }
    public required string TechnicalWarningsSummary { get; set; }
    public required string IndividualAnalysisCheckbox { get; set; }
    public required string CollegialReviewCheckbox { get; set; }
    public required string ResolutionAcceptableCheckbox { get; set; }
    public required string ResolutionRemediationCheckbox { get; set; }
    public required string ResolutionDeepReviewCheckbox { get; set; }
    public required string ResolutionRejectCheckbox { get; set; }
}
