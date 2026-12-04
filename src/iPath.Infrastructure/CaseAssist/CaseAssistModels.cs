using iPath.Application.CaseAssist;

namespace iPath.Infrastructure.CaseAssist;

public static class CaseAssistClients
{
    // One named client for every provider (redirects off); each adapter gets its own instance with its provider's address.
    public const string ClientName = "case-assist";

    public static HttpClient Create(IHttpClientFactory clients, AssistProviderOptions options)
    {
        var client = clients.CreateClient(ClientName);
        client.BaseAddress = options.BaseUrl;
        client.Timeout = Timeout.InfiniteTimeSpan;
        client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
        return client;
    }
}

// The configured providers, one adapter each. A provider that could not be set up is not listed (CaseAssistConfiguration has logged why).
public sealed class CaseAssistModels : ICaseAssistModels
{
    private readonly Dictionary<string, ICaseAssistModel> byName = new(StringComparer.Ordinal);

    public CaseAssistModels(CaseAssistConfiguration configuration, IHttpClientFactory clients, FakeCaseAssistScript script, TimeProvider time)
    {
        foreach (var options in configuration.Providers)
        {
            ICaseAssistModel model = options.Kind switch
            {
                ProviderKind.OpenAi => new OpenAiCompatibleModel(options, CaseAssistClients.Create(clients, options), time),
                ProviderKind.Gemini => new GeminiModel(options, CaseAssistClients.Create(clients, options), time),
                _ => new FakeCaseAssistModel(options, script),
            };
            byName[options.Name] = model;
        }

        Usable = configuration.Providers.Select(p => new AssistProviderInfo(p.Name, p.Model, byName[p.Name].External)).ToList();
        DefaultProvider = configuration.DefaultProvider;
        Configured = configuration.Status;
    }

    public IReadOnlyList<AssistProviderInfo> Usable { get; }

    public IReadOnlyList<AssistProviderStatus> Configured { get; }

    public string? DefaultProvider { get; }

    public ICaseAssistModel? Find(string name) => byName.GetValueOrDefault(name);
}
