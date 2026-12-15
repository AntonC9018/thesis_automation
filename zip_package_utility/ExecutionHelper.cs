using Common;
using DocumentDatabase;
using FmiWebsiteInterop.Api;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScheduleLib.Core.Services;
using ScheduleLib.Theses.Parsing;
using ThesisReview;

internal static class ExecutionHelper
{
    public static ServiceProvider CreateServiceProvider(
        Action<IServiceCollection>? configure = null)
    {
        var cbuilder = new ConfigurationBuilder();
        cbuilder.SetBasePath(AppContext.BaseDirectory);
        cbuilder.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
        var configuration = cbuilder.Build();
        
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        Registration.Register(services);
        services
            .AddOptions<ScannedThesisDocumentsRecognizerSettings>()
            .BindConfiguration("ScannedThesisImages");
        services
            .AddOptions<ThesisWorkbookSettings>()
            .BindConfiguration("ThesisWorkbook");
        ItUsmWebsiteApi.Register(services);
        ThesisListParser.Register(services);
        services.AddKeyedSingleton<INameRemapper, DoNothingNameRemapper>(NameMappingKeys.Teacher);
        services.AddKeyedSingleton<INameRemapper, StudentNameRemapper>(NameMappingKeys.Student);

        services
            .AddOptions<ErrorSettings>()
            .Configure(opts =>
            {
                opts.NonCritical.Add(typeof(AmbiguousDocumentError));
            });
        
        configure?.Invoke(services);
        var sp = services.BuildServiceProvider(validateScopes: true);
        return sp;
    }

    public static BaseExecutionContext CreateBaseExecutionContext(
        IServiceProvider sp,
        CancellationToken cancellationToken)
    {
        var history = ActivatorUtilities.CreateInstance<ExecutionEventsHistory>(sp, []);
        var errorSink = new ErrorSink();
        var errorAdder = sp.GetRequiredService<ErrorAdder>();
        return new()
        {
            CancellationToken = cancellationToken,
            Errors = new()
            {
                Adder = errorAdder,
                UnderlyingErrorSink = errorSink,
            },
            Events = new()
            {
                Adder = history,
                History = history,
            },
        };
    }

    public static async ValueTask<TaskExecutionContext> CreateTaskExecutionContext(
        BaseExecutionContext context,
        IServiceProvider sp,
        ThesisWorkbookSettings settings)
    {
        ThesisList thesesList;
        switch (settings.Source)
        {
            case ThesisImportSource.Workbook:
                thesesList = await ParseWorkbookTheses();
                break;
            case ThesisImportSource.FmiWebsiteJson:
                thesesList = FmiWebsiteThesesImporter.ImportFromPath(
                    path: settings.Path,
                    thesisType: ThesisType.Licenta,
                    teacherNameRemapper: sp.GetRequiredKeyedService<INameRemapper>(NameMappingKeys.Teacher),
                    studentNameRemapper: sp.GetRequiredKeyedService<INameRemapper>(NameMappingKeys.Student));
                break;
            default:
                throw new InvalidOperationException(
                    $"Unsupported theses import source '{settings.Source}'.");
        }

        var workbook = ThesisWorkbookDomain.Create(thesesList.Items);
        context.Events.Add(
            KnownExecutionEvents.ParsedThesisWorkbook,
            settings.Path);
        sp.SetAmbient(workbook);

        return new()
        {
            Base = context,
            ServiceProvider = sp,
        };

        async ValueTask<ThesisList> ParseWorkbookTheses()
        {
            var thesisFileParser = sp.GetRequiredService<ThesisListParser>();
            await using var thesisFile = new FileStream(
                settings.Path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            return thesisFileParser.Parse(thesisFile, ThesisType.Licenta);
        }
    }
}



