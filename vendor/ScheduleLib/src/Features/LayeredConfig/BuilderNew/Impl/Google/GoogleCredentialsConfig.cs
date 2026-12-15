using Anton.LayeredData;
using Anton.LayeredData.Options;
using AutoConstructor.Attributes;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Anton.Utilities;
using IConfiguration = Microsoft.Extensions.Configuration.IConfiguration;

namespace ScheduleLib.Application.Config;

public sealed class GoogleCredentialsConfig
{
    public string? CredentialsPath { get; set; }

    // user = teacher name
    public bool? SaveCredentials { get; set; }
    public IGoogleApiKeysSource? ApiKeysSource { get; set; }

    public static void Register(IServiceCollection services)
    {
        var hierarchy = services.AddOpenHierarchy<IGoogleApiKeysSource>();
        hierarchy
            .AddDerived<ManualGoogleApiKeysSource>()
            .SetImmutable();
        hierarchy
            .AddDerived<MarkedConfigurationApiKeysSource>()
            .SetImmutable();
        hierarchy
            .AddDerived<GlobalConfigurationApiKeysSource>()
            .SetImmutable();

        services.RegisterBasicOperationsAndMergers<GoogleCredentialsConfig>();
    }

    public BuiltGoogleCredentialsConfig Build()
    {
        string? credentialsPath = null;
        if (SaveCredentials is true)
        {
            if (CredentialsPath == null)
            {
                throw new GoogleCredentialsPathMissingException();
            }
            credentialsPath = CredentialsPath;
        }
        return new()
        {
            ApiKeysSource = ApiKeysSource ?? throw new GoogleApiKeysSourceMissingException(),
            CredentialsPath = credentialsPath,
        };
    }
}

/// <summary>The configured source has no Google API keys; a login or reconfiguration can fix this.</summary>
public sealed class GoogleApiKeysMissingException(string message) : InvalidOperationException(message);

public interface IGoogleApiKeysSource
{
    public ValueTask<ClientSecrets> Get(IServiceProvider sp, CancellationToken cancellationToken);
}

[AutoConstructor]
public sealed partial class GlobalConfigurationApiKeysSource : IGoogleApiKeysSource
{
    private readonly string _serviceKey;

    public ValueTask<ClientSecrets> Get(IServiceProvider sp, CancellationToken cancellationToken)
    {
        var binder = sp.GetRequiredService<DynamicOptionsBinder<ClientSecrets>>();
        var config = sp.GetRequiredService<IConfiguration>();
        var section = config.GetSection(_serviceKey);
        if (!section.Exists())
        {
            throw new GoogleApiKeysMissingException("Secrets not contained in IConfiguration");
        }
        var ret = binder.Get(section);
        return ValueTask.FromResult(ret);
    }
}

[AutoConstructor]
public sealed partial class MarkedConfigurationApiKeysSource : IGoogleApiKeysSource
{
    private readonly string _serviceKey;

    public ValueTask<ClientSecrets> Get(IServiceProvider sp, CancellationToken cancellationToken)
    {
        var secretsResolver = sp.GetRequiredService<MarkedDynamicOptionsResolver<ClientSecrets>>();
        var value = secretsResolver.Resolve(_serviceKey);
        if (value == null)
        {
            throw new GoogleApiKeysMissingException("Secrets not contained in IConfiguration");
        }
        return ValueTask.FromResult(value);
    }
}

public sealed class ManualGoogleApiKeysSource : IGoogleApiKeysSource
{
    public required ClientSecrets Value { get; set; }

    public ValueTask<ClientSecrets> Get(IServiceProvider sp, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult(Value);
    }
}

public readonly struct BuiltGoogleCredentialsConfig
{
    public required string? CredentialsPath { get; init; }
    public required IGoogleApiKeysSource ApiKeysSource { get; init; }
}

public sealed class GoogleCredentialResolver : IDisposable
{
    private readonly List<GoogleAuthorizationCodeFlow> _flows = [];

    public void Dispose()
    {
        foreach (var flow in _flows)
        {
            flow.Dispose();
        }
    }

    private readonly CurrentUserNameProvider _userNameProvider;
    private readonly IServiceProvider _sp;

    public GoogleCredentialResolver(CurrentUserNameProvider userNameProvider, IServiceProvider sp)
    {
        _userNameProvider = userNameProvider;
        _sp = sp;
    }

    private ILogger Logger =>
        (ILogger?) _sp.GetService<ILogger<GoogleCredentialResolver>>() ?? NullLogger.Instance;

    public async Task<UserCredential> Resolve(
        BuiltGoogleCredentialsConfig config,
        string[] requiredScopes,
        CancellationToken cancellationToken)
    {
        if (_sp.GetService<IGoogleCredentialAuthorization>() is { } authorization)
        {
            return await authorization.Resolve(
                new GoogleCredentialRequest(
                    config,
                    requiredScopes,
                    _userNameProvider.Get(),
                    _sp),
                cancellationToken);
        }

        // Legacy hosts may refresh provisioned credentials, but never initiate consent.
        var user = _userNameProvider.Get();
        if (config.CredentialsPath is null)
        {
            throw new AuthenticationRequiredException(provider: "google", teacher: user);
        }

        ClientSecrets secrets;
        try
        {
            secrets = await config.ApiKeysSource.Get(_sp, cancellationToken);
        }
        catch (GoogleApiKeysMissingException error)
        {
            throw TranslatedFailureLog.Translated(
                Logger,
                new AuthenticationRequiredException(
                    provider: "google",
                    teacher: user,
                    innerException: error));
        }

        bool HasIncompleteClientSecrets()
        {
            if (string.IsNullOrWhiteSpace(secrets.ClientId))
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(secrets.ClientSecret))
            {
                return true;
            }
            return false;
        }

        if (HasIncompleteClientSecrets())
        {
            throw new AuthenticationRequiredException(provider: "google", teacher: user);
        }

        var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
        {
            ClientSecrets = secrets,
            Scopes = requiredScopes,
            DataStore = config.CredentialsPath is { } path ? new FileDataStore(path, true) : null,
        });
        _flows.Add(flow);
        var token = await flow.LoadTokenAsync(user, cancellationToken);
        if (token is null
            || requiredScopes.Except(token.Scope?.Split(' ') ?? [])
                .Any())
        {
            throw new AuthenticationRequiredException(provider: "google", teacher: user);
        }

        var credential = new UserCredential(
            flow,
            user,
            token);
        try
        {
            if (token.IsStale && !(await credential.RefreshTokenAsync(cancellationToken)))
            {
                throw new AuthenticationRequiredException(provider: "google", teacher: user);
            }
        }
        catch (TokenResponseException error) when (GoogleTokenErrors.RequiresLogin(error))
        {
            throw TranslatedFailureLog.Translated(
                Logger,
                new AuthenticationRequiredException(
                    provider: "google",
                    teacher: user,
                    innerException: error),
                error.Error?.Error);
        }
        return credential;
    }
}

public sealed class GoogleHttpClientProvider : HttpClientFactory
{
    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<GoogleHttpClientProvider>();
    }

    protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args)
    {
        var handler = base.CreateHandler(args);
        return handler;
    }
}

public sealed class GoogleTaskRunnerProvider
{
    public const string Key = "Google";

    private readonly LimitedTaskRunnerProvider _provider;

    public GoogleTaskRunnerProvider([FromKeyedServices(Key)] LimitedTaskRunnerProvider provider)
    {
        _provider = provider;
    }

    public LimitedTaskRunner Create(CancellationToken cancellationToken)
    {
        return _provider.Create(cancellationToken);
    }

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<GoogleTaskRunnerProvider>();
        services.AddKeyedSingleton(
            Key,
            (sp, key) =>
            {
                _ = sp;
                _ = key;
                return new LimitedTaskRunnerProvider(maxConcurrentTasks: 20);
            });
    }
}

[AutoConstructor]
public sealed partial class GoogleApiHelper
{
    public readonly GoogleTaskRunnerProvider RunnerProvider;
    public readonly GoogleCredentialResolver CredentialResolver;
    private readonly GoogleHttpClientProvider _httpClientProvider;

    public BaseClientService.Initializer CreateServiceInitializer(UserCredential credential)
    {
        return new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "Schedule",
            HttpClientFactory = _httpClientProvider,
        };
    }

    public static void Register(IServiceCollection services)
    {
        GoogleHttpClientProvider.Register(services);
        GoogleTaskRunnerProvider.Register(services);
        services.AddScoped<GoogleApiHelper>();
        services.AddScoped<GoogleCredentialResolver>();
    }
}

public readonly record struct GoogleCredentialRequest(
    BuiltGoogleCredentialsConfig Config,
    string[] Scopes,
    string Teacher,
    IServiceProvider Services);

/// <summary>Operational authorization contract: implementations must never initiate consent.</summary>
public interface IGoogleCredentialAuthorization
{
    Task<UserCredential> Resolve(GoogleCredentialRequest request, CancellationToken cancellationToken);
}

public sealed class AuthenticationRequiredException : Exception
{
    public string Provider { get; }
    public string LoginCommand { get; }

    public AuthenticationRequiredException(
        string provider,
        string teacher,
        Exception? innerException = null)
        : base(
            $"{provider} authorization is missing or unusable. Run: {BuildLoginCommand(provider: provider, teacher: teacher)}",
            innerException)
    {
        Provider = provider;
        LoginCommand = BuildLoginCommand(provider: provider, teacher: teacher);
    }

    private static string BuildLoginCommand(string provider, string teacher)
    {
        var escapedTeacher = teacher.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"schedulelib auth login {provider} --profile \"{escapedTeacher}\"";
    }
}
