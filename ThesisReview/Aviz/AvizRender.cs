using System.Text;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Common;
using DocxConversion;
using Word = Microsoft.Office.Interop.Word;
using ScheduleLib.Helper;
using SimpleName;
using UniversityModels;
using ThesisReview;
using WordPdfConversion;

namespace Aviz;

public readonly record struct TemplateModelCreationError(
    DocumentId DocumentId,
    Exception InnerException);

public readonly struct TemplateModelCreationErrorSink(ErrorSink Sink)
{
    public void AddError(DocxPdfConversionError error)
    {
        Sink.Add(error);
    }
}

public static class AvizRenderExtensions
{
    extension(AvizBuilder builder)
    {
        public AvizTemplateDataModel Build()
        {
            var validationResult = builder.GetValidation();
        }

        public async Task Render(Config config, CancellationToken cancellationToken)
        {

            var model = builder.Model;
            var fileName = config.NamingFunc(model);
            if (Path.GetDirectoryName(fileName) is { } dirName)
            {
                Directory.CreateDirectory(dirName);
            }
            var map = config.Localization.Get(model.Language);

            string GetSpecialtyCode()
            {
                return ThesisTemplateData.GetSpecialtyCode(model.Thesis);
            }

            string ConvertRichText1(RichTextInterpolatedStringHandler t)
            {
                return ConvertRichText(t.Build());
            }
            string ConvertRichText(IRichTextNode? t)
            {
                if (t == null)
                {
                    return "";
                }
                var sb = new StringBuilder();
                t.ToRawXmlForInterpolation(sb, new()
                {
                });
                return sb.ToString();
            }

            string GetTemplatePath()
            {
                if (model.Language == Language.Ru)
                {
                    return "data/aviz_template_ru.docx";
                }
                throw new NotSupportedException(model.Language.ToString());
            }

            string GetThesisName()
            {
                var x = model.Thesis.ThesisName[model.Language];
                if (x == null)
                {
                    throw new InvalidOperationException($"Thesis name for {model.Language} not specified");
                }
                var rt = RichTextFactory.Caps(x);
                var ret = ConvertRichText(rt);
                return ret;
            }

            string Name(OneForEachEnumMemberArray<Language, Name?> name)
            {
                var x = name[model.Language];
                if (x == null)
                {
                    throw new InvalidOperationException($"Student name for {model.Language} not specified");
                }
                return x.ToString(new()
                {
                    IncludePatronymic = false,
                });
            }

            string Conclusion()
            {
                if (model.ConclusionSectionOverride is { } c)
                {
                    return ConvertRichText(c);
                }

                if (model.Language == Language.Ru)
                {
                    return ConvertRichText1($"""
                    {model.GetThesisTypeNominative(config.Localization)} соответствует всем требованиям, предъявляемым к данному виду работ.
                    """);
                }
                else
                {
                    throw new NotImplementedException();
                }
            }

            string Contents()
            {
                if (model.ContentsOverviewOverride is { } c)
                {
                    return ConvertRichText(c);
                }
                var thesis = map.MapThesisType(model.Thesis.Degree, Case.Genitive);
                var specialty = map.MapSpecialty(model.Thesis.Specialty);
                var relevance = model.RelevanceExplanation!;
                return ConvertRichText1($"""
                Тема {thesis} полностью соответствует специальности «{specialty}».
                Актуальность исследования {relevance}.
                """);
            }

            string Formatting()
            {
                if (model.FormattingOverviewOverride is { } f)
                {
                    return ConvertRichText(f);
                }

                if (model.Language == Language.Ru)
                {
                    string chapterText = model.Thesis.ChapterCount switch
                    {
                        1 => "одну",
                        2 => "две",
                        3 => "три",
                        4 => "четыре",
                        _ => throw new NotSupportedException(),
                    };
                    var appendices = model.Thesis.HasAppendices ? ", приложения" : "";

                    return ConvertRichText1($"""
                    {model.GetThesisTypeNominative(config.Localization)} включает титульный лист, содержание, введение, {chapterText} основные главы, 
                    выводы, библиографию{appendices} и декларацию об ответственности. 
                    Материал изложен последовательно, структура работы логична и обеспечивает достижение поставленной цели исследования.
                    """);
                }
                throw new NotImplementedException();
            }

            string Grade()
            {
                if (model.GradeSectionOverride is { } g)
                {
                    return ConvertRichText(g);
                }

                if (model.Language == Language.Ru)
                {
                    return model.Grade switch
                    {
                        10 => ConvertRichText1($"Автор работы заслуживает высшей оценки: 10 (десять)."),
                        9 => ConvertRichText1($"Автор работы заслуживает высокой оценки: 9 (девять)."),
                        8 => ConvertRichText1($"Автор работы заслуживает хорошей оценки: 8 (восемь)."),
                        _ => throw new NotImplementedException(),
                    };
                }
                throw new NotImplementedException();
            }

            string Quality()
            {
                if (model.QualityOverviewOverride is { } q)
                {
                    return ConvertRichText(q);
                }

                if (model.Language == Language.Ru)
                {
                    var whatDidWithResults = model.WhatDidWithResults!;
                    return ConvertRichText1($"""
                    Полученные результаты {whatDidWithResults}.
                    Представленные решения являются обоснованными как с технической, так и с практической точки зрения.
                    """);
                }
                throw new NotImplementedException();
            }

            string Responsibility()
            {
                if (model.ResponsibilityOverviewOverride is { } r)
                {
                    return ConvertRichText(r);
                }

                var learnedWhileWorking = model.LearnedWhileWriting!;
                if (model.Language == Language.Ru)
                {
                    string a = model.Thesis.StudentGender switch
                    {
                        Gender.Male => "",
                        Gender.Female => "а",
                        _ => throw new NotSupportedException(),
                    };
                    if (model.Language == Language.Ru)
                    {
                        return ConvertRichText1($"""
                        Автор диссертации {model.FormattedStudentNameInTargetLanguage()} проявил{a} себя как ответственный, дисциплинированный и заинтересованный студент.
                        В процессе выполнения работы {learnedWhileWorking},
                        своевременно выполнял{a} поставленные задачи и учитывал{a} рекомендации научного руководителя.
                        """);
                    }
                }
                throw new NotImplementedException();
            }

            string Relevance()
            {
                if (model.RelevanceOverviewOverride is { } r)
                {
                    return ConvertRichText(r);
                }

                if (model.Language == Language.Ru)
                {
                    return ConvertRichText1($"""
                    Работа обладает прикладной ценностью, поскольку {model.AppliedValue!}. 
                    {model.PracticalUses!}
                    """);
                }
                throw new NotImplementedException();
            }

            var renderModel = new AvizTemplateDataModel
            {
                Specialty = map.MapSpecialty(model.Thesis.Specialty),
                DegreeTypeGenitive = map.MapThesisType(model.Thesis.Degree, Case.Genitive),
                Group = model.Thesis.Group.Value,
                SpecialtyCode = GetSpecialtyCode(),
                TodaysDate = model.Date.ToString("dd.MM.yy"),
                ThesisName = GetThesisName(),
                StudentName = Name(model.Thesis.StudentName),
                TeacherName = Name(model.Thesis.TeacherName),
                TeacherQualification = map.MapTeacherQualification(model.Thesis.TeacherQualification),
                ConclusionsSection = Conclusion(),
                ContentsOverview = Contents(),
                FormattingOverview = Formatting(),
                GradeSection = Grade(),
                QualityOverview = Quality(),
                RelevanceOverview = Relevance(),
                ResponsibilityOverview = Responsibility(),
            };
            await DocxTemplateApi.ProcessTemplate(
                outputFile: fileName,
                templatePath: GetTemplatePath(),
                model: renderModel,
                cancellationToken: cancellationToken,
                openInExplorer: config.OpenInExplorer);

            cancellationToken.ThrowIfCancellationRequested();
            WordPageCountChecker.EnsureSinglePage(fileName);
        }
    }

    extension (AvizBuilderModel model)
    {
        public string FormattedStudentNameInTargetLanguage()
        {
            var student = model.Thesis.StudentName[model.Language];
            if (student == null)
            {
                throw new InvalidOperationException("Student name not specified for the target language");
            }
            var studentName = student.ToString(new()
            {
                IncludePatronymic = false,
            });
            return studentName;
        }

        public string GetThesisTypeNominative(LocalizationProvider provider)
        {
            var map = provider.Get(model.Language);
            ReadOnlySpan<char> thesis1 = map.MapThesisType(model.Thesis.Degree, Case.Nominative);
            string thesis = $"{char.ToUpper(thesis1[0])}{thesis1[1 ..]}";
            return thesis;
        }
    }
}

internal static class WordPageCountChecker
{
    public static void EnsureSinglePage(string documentPath)
    {
        var fullPath = Path.GetFullPath(documentPath);
        var pageCount = GetPageCount(fullPath);
        if (pageCount != 1)
        {
            throw new InvalidOperationException(
                $"Expected generated aviz document '{fullPath}' to be exactly 1 page, but Word reported {pageCount} pages.");
        }
    }

    private static int GetPageCount(string documentPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Word page count checks require Microsoft Word automation on Windows.");
        }

        return GetPageCountOnWindows(documentPath);
    }

    [SupportedOSPlatform("windows")]
    private static int GetPageCountOnWindows(string documentPath)
    {
        int pageCount = 0;
        ExceptionDispatchInfo? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                pageCount = GetPageCountInCurrentThread(documentPath);
            }
            catch (Exception ex)
            {
                exception = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        exception?.Throw();
        return pageCount;
    }

    [SupportedOSPlatform("windows")]
    private static int GetPageCountInCurrentThread(string documentPath)
    {
        Word.Application? word = null;
        Word.Document? document = null;
        try
        {
            word = new Word.Application
            {
                Visible = false,
                DisplayAlerts = Word.WdAlertLevel.wdAlertsNone,
            };
            document = word.Documents.Open(
                FileName: documentPath,
                ConfirmConversions: false,
                ReadOnly: true,
                AddToRecentFiles: false,
                Visible: false);
            document.Repaginate();
            return document.ComputeStatistics(Word.WdStatistic.wdStatisticPages);
        }
        finally
        {
            if (document != null)
            {
                document.Close(Word.WdSaveOptions.wdDoNotSaveChanges);
                Marshal.FinalReleaseComObject(document);
            }

            if (word != null)
            {
                word.Quit(Word.WdSaveOptions.wdDoNotSaveChanges);
                Marshal.FinalReleaseComObject(word);
            }
        }
    }
}

public sealed class AvizTemplateDataModel
{
    public required string SpecialtyCode { get; set; }
    public required string Specialty { get; set; }
    public required string DegreeTypeGenitive { get; set; }
    public required string Group { get; set; }
    public required string ThesisName { get; set; }
    public required string StudentName { get; set; }
    public required string TeacherName { get; set; }
    public required string TeacherQualification { get; set; }
    public required string ContentsOverview { get; set; }
    public required string QualityOverview { get; set; }
    public required string RelevanceOverview { get; set; }
    public required string FormattingOverview { get; set; }
    public required string ResponsibilityOverview { get; set; }
    public required string ConclusionsSection { get; set; }
    public required string GradeSection { get; set; }
    public required string TodaysDate { get; set; }
}

public sealed class DocxConversionQueue
{
}
public sealed class ValidationContextFactory
{
}
public sealed class ValidationContext
{
}

public sealed class Config()
{
    public required Func<AvizBuilderModel, string> NamingFunc { get; set; }
    public required Func<FormularBuilderModel, string> FormularNamingFunc { get; set; }
    public required LocalizationProvider Localization { get; set; }
    public bool OpenInExplorer { get; set; } = true;
    public required DocxConversionQueue Queue { get; set; }
    public required ValidationContextFactory ValidationContextFactory { get; set; }
    public required IDocxPdfConverter PdfConverter { get; set; } 
}
