using MockCohort.Plan;
using MockCohort.Rendering;

namespace MockCohort.Pages;

/// <summary>
/// Draws the pages students hand in. The headings and labels are those of the real forms,
/// everything else is made up.
/// </summary>
public sealed class FormPages(FontSet _fonts, int _year)
{
    private const string EmptyField = "______________________";

    public string Draw(ScannedPage page, DeterministicRandom random)
    {
        return page switch
        {
            { Kind: PageKind.Useless } => new SvgPage(_fonts).ToString(),
            { Kind: PageKind.TitlePage, Thesis: { } thesis, Language: { } language } =>
                DrawTitlePage(thesis, language, random),
            { Kind: PageKind.Aviz, Language: PageLanguage.Ro } => DrawAvizRo(page, random),
            { Kind: PageKind.Aviz, Language: PageLanguage.Ru } => DrawAvizRu(page, random),
            { Kind: PageKind.Formular, Language: PageLanguage.Ro } => DrawFormular(page, random),
            { Kind: PageKind.Declaration, Language: PageLanguage.Ro } => DrawDeclaration(page, random),
            _ => throw new ArgumentException($"There is no {page.Kind} in {page.Language}.", nameof(page)),
        };
    }

    public string DrawTitlePage(
        Thesis thesis,
        PageLanguage language,
        DeterministicRandom random)
    {
        return language switch
        {
            PageLanguage.Ro => DrawTitlePage(
                thesis,
                language,
                random,
                university: "UNIVERSITATEA DE STAT DIN MOLDOVA",
                faculty: "FACULTATEA DE MATEMATICĂ ȘI INFORMATICĂ",
                department: "DEPARTAMENTUL INFORMATICĂ",
                program: thesis.Program.NameRo,
                type: thesis.Type == ThesisType.Master ? "Teză de master" : "Teză de licență",
                departmentHeadLabel: "Director de departament:",
                supervisorLabel: "Conducător științific:",
                authorLabel: "Autor:",
                city: "CHIȘINĂU"),
            PageLanguage.Ru => DrawTitlePage(
                thesis,
                language,
                random,
                university: "МОЛДАВСКИЙ ГОСУДАРСТВЕННЫЙ УНИВЕРСИТЕТ",
                faculty: "ФАКУЛЬТЕТ МАТЕМАТИКИ И ИНФОРМАТИКИ",
                department: "ДЕПАРТАМЕНТ ИНФОРМАТИКИ",
                program: thesis.Program.NameRu,
                type: thesis.Type == ThesisType.Master ? "Магистерская работа" : "Дипломная работа",
                departmentHeadLabel: "Директор департамента:",
                supervisorLabel: "Научный руководитель:",
                authorLabel: "Автор:",
                city: "КИШИНЕВ"),
            _ => throw new ArgumentOutOfRangeException(nameof(language)),
        };
    }

    private string DrawTitlePage(
        Thesis thesis,
        PageLanguage language,
        DeterministicRandom random,
        string university,
        string faculty,
        string department,
        string program,
        string type,
        string departmentHeadLabel,
        string supervisorLabel,
        string authorLabel,
        string city)
    {
        var student = thesis.Student!.GetName(language);
        var page = new SvgPage(_fonts);
        page.Text(university, size: 15, isBold: true, TextAlignment.Center);
        page.Text(faculty, size: 14, isBold: true, TextAlignment.Center);
        page.Text(department, size: 14, isBold: true, TextAlignment.Center);
        page.Y = 210;
        page.Text(student, size: 18, isBold: true, TextAlignment.Center);
        page.Y = 270;
        page.Text(
            thesis.Title.Get(language).ToUpperInvariant(),
            size: 17,
            isBold: true,
            TextAlignment.Center);
        page.Y = 390;
        page.Text($"{thesis.Program.Code} {program}", size: 14, alignment: TextAlignment.Center);
        page.Y = 430;
        page.Text(type, size: 16, isBold: true, TextAlignment.Center);
        page.Y = 530;
        page.Signature(departmentHeadLabel, MockNames.DepartmentHead.GetName(language), random);
        page.Y += 18;
        page.Signature(supervisorLabel, thesis.Supervisor.GetName(language), random);
        page.Y += 18;
        page.Signature(authorLabel, $"{student}, {thesis.Group}", random);
        page.Y = SvgPage.Height - 80;
        page.Text($"{city} – {_year}", size: 14, isBold: true, TextAlignment.Center);
        return page.ToString();
    }

    private string DrawAvizRo(ScannedPage page, DeterministicRandom random)
    {
        var (thesis, student, title) = GetContent(page);
        var type = thesis.Type == ThesisType.Master ? "teza de master" : "teza de licență";

        var svg = new SvgPage(_fonts);
        svg.Text("AVIZ", size: 20, isBold: true, TextAlignment.Center);
        svg.Text($"la {type}", size: 14, alignment: TextAlignment.Center);
        svg.Y += 16;
        svg.Text($"pe tema: „{title}”");
        svg.Y += 8;
        svg.Text($"Elaborată de studentul: {student}");
        svg.Y += 8;
        svg.Text($"Programul de studii: {thesis.Program.Code} {thesis.Program.NameRo}");
        svg.Y += 16;
        svg.Text("""
            Lucrarea corespunde cerințelor și are o structură clară. Autorul a descris problema, a
            comparat soluțiile existente și a construit un program care funcționează. Rezultatele sunt
            prezentate pe înțelesul tuturor, iar concluziile rezultă din experimente.
            """.ReplaceLineEndings(" "));
        svg.Y += 12;
        svg.Text($"Nota propusă: {random.Next(3) + 8}");
        svg.Y += 40;
        svg.Signature("Conducător științific:", thesis.Supervisor.Name, random);
        return svg.ToString();
    }

    private string DrawAvizRu(ScannedPage page, DeterministicRandom random)
    {
        var (thesis, student, title) = GetContent(page);
        var type = thesis.Type == ThesisType.Master ? "магистерскую работу" : "дипломную работу";

        var svg = new SvgPage(_fonts);
        svg.Text("Отзыв руководителя", size: 20, isBold: true, TextAlignment.Center);
        svg.Text($"на {type}", size: 14, alignment: TextAlignment.Center);
        svg.Y += 16;
        svg.Text($"на тему: «{title}»");
        svg.Y += 8;
        svg.Text($"Разработанной студентом: {student}");
        svg.Y += 8;
        svg.Text($"Специальность: {thesis.Program.Code} {thesis.Program.NameRu}");
        svg.Y += 16;
        svg.Text("""
            Содержание соответствует требованиям и имеет понятную структуру. Автор описал задачу,
            сравнил известные решения и построил программу, которая действительно выполняется.
            Результаты изложены доступно, а выводы следуют из проведённых опытов.
            """.ReplaceLineEndings(" "));
        svg.Y += 12;
        svg.Text($"Предлагаемая оценка: {random.Next(3) + 8}");
        svg.Y += 40;
        svg.Signature("Научный руководитель:", thesis.Supervisor.GetName(PageLanguage.Ru), random);
        return svg.ToString();
    }

    private string DrawFormular(ScannedPage page, DeterministicRandom random)
    {
        var (thesis, _, _) = GetContent(page);

        // Without a name the supervisor would still narrow down the student.
        var supervisor = page.StudentName is null ? "" : thesis.Supervisor.Name;

        var svg = new SvgPage(_fonts);
        svg.Text(
            "FORMULAR DE EVALUARE A ORIGINALITĂȚII",
            size: 16,
            isBold: true,
            TextAlignment.Center);
        svg.Text("VERIFICAREA ANTIPLAGIAT", size: 14, isBold: true, TextAlignment.Center);
        svg.Y += 20;
        svg.TableRow("Autorul tezei/proiectului/lucrării", page.StudentName ?? "");
        svg.TableRow("Titlul tezei/proiectului/lucrării", page.ThesisTitle ?? "");
        svg.TableRow("Conducător științific", supervisor);
        svg.TableRow("Data raportului", $"{random.Next(28) + 1:00}.05.{_year}");
        svg.Y += 20;
        svg.Text("Indicatorii din raportul de similitudine", size: 13, isBold: true);
        svg.Y += 6;
        svg.TableRow("Coeficientul 1", $"{random.Next(min: 1, max: 20):0.0}%".Replace('.', ','));
        svg.TableRow("Coeficientul 2", $"{random.Next(min: 0, max: 5):0.0}%".Replace('.', ','));
        svg.Y += 20;
        svg.Text("Concluzie: lucrarea este originală și poate fi susținută.");
        svg.Y += 40;
        svg.Signature("Responsabil:", MockNames.DepartmentHead.Name, random);
        return svg.ToString();
    }

    private string DrawDeclaration(ScannedPage page, DeterministicRandom random)
    {
        var (_, student, title) = GetContent(page);

        var svg = new SvgPage(_fonts);
        svg.Text(
            "DECLARAȚIE PRIVIND CONTRIBUȚIA PROPRIE",
            size: 16,
            isBold: true,
            TextAlignment.Center);
        svg.Text(
            "ȘI UTILIZAREA INSTRUMENTELOR DE INTELIGENȚĂ ARTIFICIALĂ",
            size: 13,
            isBold: true,
            TextAlignment.Center);
        svg.Y += 24;
        svg.Text($"Subsemnatul(a) {student}, autor / autoare");
        svg.Text($"al tezei cu titlul „{title}”,");
        svg.Text("declar pe propria răspundere următoarele:");
        svg.Y += 12;
        svg.Text("1. Lucrarea este rezultatul muncii mele, iar sursele folosite sunt citate.");
        svg.Y += 6;
        svg.Text("2. Am folosit instrumente de inteligență artificială doar pentru corectarea textului.");
        svg.Y += 6;
        svg.Text("3. Am verificat tot ce au produs aceste instrumente și răspund pentru conținut.");
        svg.Y += 50;
        svg.Signature("Semnătura:", $"{random.Next(28) + 1:00}.05.{_year}", random);
        return svg.ToString();
    }

    /// <summary>The middle of a thesis, which says nothing about its author.</summary>
    public string DrawBodyPage(int number)
    {
        var page = new SvgPage(_fonts);
        page.Text($"Capitolul {number}", size: 16, isBold: true);
        page.Y += 12;
        for (int i = 0; i < 4; i++)
        {
            page.Text("""
                Acest text umple pagina și nu spune nimic despre autor. El arată doar că după pagina de
                titlu urmează conținutul obișnuit, împărțit în capitole și paragrafe.
                """.ReplaceLineEndings(" "));
            page.Y += 10;
        }
        return page.ToString();
    }

    private static (Thesis Thesis, string Student, string Title) GetContent(ScannedPage page)
    {
        return (
            Thesis: page.Thesis ?? throw new ArgumentException("The page has no thesis.", nameof(page)),
            Student: page.StudentName ?? EmptyField,
            Title: page.ThesisTitle ?? EmptyField);
    }
}
