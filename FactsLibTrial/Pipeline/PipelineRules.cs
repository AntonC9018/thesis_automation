using FactsLib;

namespace FactsLibTrial.Pipeline;

public sealed record SplitInputs(Scan Scan);

public sealed record OcrInputs(Page Page);

public sealed record InterpretInputs(PageText Text);

public sealed record AssignPagesInputs(
    Scan Scan,
    FactCollection<Page> Pages,
    FactCollection<PageContent> Contents,
    FactCollection<Student> Students,
    FactCollection<ThesisOwner> ThesisOwners);

public sealed record ReadThesisInputs(ThesisPdf Thesis);

public sealed record AssignThesisInputs(ThesisFront Front, FactCollection<Student> Students);

public sealed record PackInputs(
    Student Student,
    ThesisOwner? ThesisOwner,
    ThesisPdf? Thesis,
    ThesisFront? Front,
    FactCollection<PageOwner> Owners,
    FactCollection<PageContent> Contents,
    FactCollection<PageText> Texts);

public sealed record PackOutputs(Completeness Completeness, Package? Package);

public sealed class PipelineRules
{
    public PipelineRules(FactsBuilder facts)
    {
        Years = facts.PartitionKey<Year>();
        Scans = facts.InputFolder("scans");
        Theses = facts.InputFolder("theses");
        facts.Kind<Student>();
        facts.Kind<ThesisPdf>();
        facts.Kind<Scan>();
        facts.Kind<Page>();
        facts.Kind<PageText>();
        facts.Kind<PageContent>();
        facts.Kind<PageOwner>();
        facts.Kind<ThesisFront>();
        facts.Kind<ThesisOwner>();
        facts.Kind<Completeness>();
        facts.Kind<Package>();
        Packages = facts.OutputFolder(
            "packages",
            folder => folder.Add((Package package) => package.Zip));

        var split = facts.Rule<SplitInputs>()
            .ProducingMany<Page>()
            .Create("split", version: 1);
        split.Anchor(inputs => inputs.Scan);
        Split = split;

        var ocr = facts.Rule<OcrInputs>()
            .Producing<PageText>()
            .Create("ocr", version: 1);
        ocr.Anchor(inputs => inputs.Page);
        Ocr = ocr;

        var interpret = facts.Rule<InterpretInputs>()
            .Producing<PageContent>()
            .Create("interpret", version: 3);
        interpret.Anchor(inputs => inputs.Text)
            .InvalidatedWhenAnyOfTheseChange(text => new { text.TextRo, text.TextRu });
        Interpret = interpret;

        var assignPages = facts.Rule<AssignPagesInputs>()
            .ProducingMany<PageOwner>()
            .Create("assign pages", version: 4);
        assignPages.Anchor(inputs => inputs.Scan)
            .InvalidatedWhenAnyOfTheseChange(scan => scan.Path);
        assignPages.LookupSet(inputs => inputs.Pages)
            .Where((inputs, page) => page.Key.Pdf == inputs.Scan.Path)
            .InvalidatedWhenAnyOfTheseChange(page => page.Key)
            .BlockedIfEmpty();
        assignPages.LookupSet(inputs => inputs.Contents)
            .Match(
                inputs => inputs.Pages,
                (page, content) => content.Page == page.Key,
                match => match.BlockedIfUnmatched());
        assignPages.LookupSet(inputs => inputs.Students)
            .InvalidatedWhenAnyOfTheseChange(student => student.Name);
        assignPages.LookupSet(inputs => inputs.ThesisOwners)
            .InvalidatedWhenAnyOfTheseChange(owner => new { owner.Student, owner.NameRu });
        AssignPages = assignPages;

        var readThesis = facts.Rule<ReadThesisInputs>()
            .Producing<ThesisFront>()
            .Create("read thesis", version: 3);
        readThesis.Anchor(inputs => inputs.Thesis);
        ReadThesis = readThesis;

        var assignThesis = facts.Rule<AssignThesisInputs>()
            .ProducingOptional<ThesisOwner>()
            .Create("assign thesis", version: 3);
        assignThesis.Anchor(inputs => inputs.Front)
            .InvalidatedWhenAnyOfTheseChange(front => new { front.NameRo, front.NameRu });
        assignThesis.LookupSet(inputs => inputs.Students)
            .InvalidatedWhenAnyOfTheseChange(student => student.Name);
        AssignThesis = assignThesis;

        var pack = facts.Rule<PackInputs>()
            .Producing<PackOutputs>()
            .Create("pack", version: 1);
        pack.Anchor(inputs => inputs.Student)
            .InvalidatedWhenAnyOfTheseChange(student => new { student.Name, student.Supervisor });
        pack.Lookup(inputs => inputs.ThesisOwner)
            .Where((inputs, owner) => owner.Student == inputs.Student.Id);
        pack.Lookup(inputs => inputs.Thesis)
            .Where((inputs, thesis) => thesis.Path == inputs.ThesisOwner!.Thesis);
        pack.Lookup(inputs => inputs.Front)
            .Where((inputs, front) => front.Thesis == inputs.ThesisOwner!.Thesis)
            .InvalidatedWhenAnyOfTheseChange(front => front.TitlePageCount);
        pack.LookupSet(inputs => inputs.Owners)
            .Where((inputs, owner) => owner.Student == inputs.Student.Id);
        pack.LookupSet(inputs => inputs.Contents)
            .Match(inputs => inputs.Owners, (owner, content) => content.Page == owner.Page)
            .InvalidatedWhenAnyOfTheseChange(content => content.Kind);
        pack.LookupSet(inputs => inputs.Texts)
            .Match(inputs => inputs.Owners, (owner, text) => text.Page == owner.Page)
            .InvalidatedWhenAnyOfTheseChange(text => text.Upright);
        Pack = pack;
    }

    public PartitionKey<Year> Years { get; }
    public InputFolder Scans { get; }
    public InputFolder Theses { get; }
    public OutputFolder Packages { get; }
    public Rule<SplitInputs, Page[]> Split { get; }
    public Rule<OcrInputs, PageText> Ocr { get; }
    public Rule<InterpretInputs, PageContent> Interpret { get; }
    public Rule<AssignPagesInputs, PageOwner[]> AssignPages { get; }
    public Rule<ReadThesisInputs, ThesisFront> ReadThesis { get; }
    public Rule<AssignThesisInputs, ThesisOwner?> AssignThesis { get; }
    public Rule<PackInputs, PackOutputs> Pack { get; }
}
