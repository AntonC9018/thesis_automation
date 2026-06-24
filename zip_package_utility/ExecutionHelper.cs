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
        string thesisExcelPath)
    {
        var thesesList = await ParseLicentaTheses();
        var workbook = ThesisWorkbookDomain.Create(thesesList.Items);
        context.Events.Add(
            KnownExecutionEvents.ParsedThesisWorkbook,
            thesisExcelPath);

        var factories = sp.GetRequiredService<DataSetFactoryRegistry>();
        return new(factories, sp)
        {
            Base = context,
            Documents = sp.GetRequiredService<UniquePathDocumentDb>(),
            Uni = workbook,
        };

        async Task<ThesisList> ParseLicentaTheses()
        {
            var thesisFileParser = sp.GetRequiredService<ThesisListParser>();
            await using var thesisFile = new FileStream(
                thesisExcelPath, 
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            var thesesList = thesisFileParser.Parse(thesisFile, ThesisType.Licenta);
            return thesesList;
        }
    }
}



