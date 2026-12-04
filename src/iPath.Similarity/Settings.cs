using Microsoft.Extensions.Configuration;

namespace iPath.Similarity;

public enum SimilarityKind
{
    Description,
    Assessment,
}

// "Sidecar": where the vector file lives and how the HTTP surface is bounded. The token comes from user secrets or the
// environment (IPATH_SIM_Sidecar__Token), never from a file in the repo; the client commands read the same keys.
public sealed record SidecarSettings(
    string DataFolder,
    int Port,
    string Token,
    string HashKey,
    string Model,
    string? FilesRoot,
    int MaxBatch,
    int MaxBodyBytes,
    int RequestsPerMinute,
    int MaxTextChars)
{
    public const string SectionName = "Sidecar";
    public const int MinTokenLength = 16;
    public const int MinHashKeyLength = 32;
    public const int DefaultPort = 5391;

    public string VectorFile => Path.Combine(DataFolder, "similarity.db");

    public static SidecarSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var folder = section["DataFolder"];
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPath", "similarity");
        }

        var token = section["Token"];
        if (string.IsNullOrWhiteSpace(token) || token.Length < MinTokenLength)
        {
            throw new InvalidOperationException($"'{SectionName}:Token' is required (at least {MinTokenLength} characters), from user secrets or the environment.");
        }

        var hashKey = section["HashKey"];
        if (string.IsNullOrWhiteSpace(hashKey) || hashKey.Length < MinHashKeyLength)
        {
            throw new InvalidOperationException($"'{SectionName}:HashKey' is required (at least {MinHashKeyLength} characters, kept outside the vector file and the repo: user secrets or the environment).");
        }

        var model = configuration["Embedding:Model"];
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("'Embedding:Model' is required.");
        }

        var settings = new SidecarSettings(
            Path.GetFullPath(folder),
            section.GetValue("Port", DefaultPort),
            token,
            hashKey,
            model,
            section["FilesRoot"] is { Length: > 0 } files ? Path.GetFullPath(files) : null,
            section.GetValue("MaxBatch", 32),
            section.GetValue("MaxBodyBytes", 4 * 1024 * 1024),
            section.GetValue("RequestsPerMinute", 6000),
            section.GetValue("MaxTextChars", TextLimit.DefaultMaxChars));
        if (settings.Port is < 0 or > 65535 || settings.MaxBatch < 1 || settings.MaxBodyBytes < 1 || settings.RequestsPerMinute < 1 || settings.MaxTextChars < 1)
        {
            throw new InvalidOperationException($"'{SectionName}': a port, batch size, body size, rate and text length must be positive.");
        }

        return settings;
    }
}

// "Embedding": an OpenAI-compatible /v1/embeddings endpoint, normally the LiteLLM in front of the DGX. ApiKey only from user
// secrets or the environment.
public sealed record EmbeddingSettings(string BaseUrl, string? ApiKey, string Model, int Parallelism, int TimeoutSeconds, bool AllowInsecureHttp = false)
{
    public const string SectionName = "Embedding";

    public static EmbeddingSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var baseUrl = section["BaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException($"'{SectionName}:BaseUrl' must be an absolute URL.");
        }

        // The API key and the case text travel to this URL: https, or plain http to this machine only and only when asked for.
        var allowHttp = section.GetValue("AllowInsecureHttp", false);
        if (uri.Scheme != Uri.UriSchemeHttps && !(allowHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        {
            throw new InvalidOperationException($"'{SectionName}:BaseUrl' must be https. Plain http is accepted to a loopback address only, with '{SectionName}:AllowInsecureHttp' set to true.");
        }

        var model = section["Model"];
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException($"'{SectionName}:Model' is required.");
        }

        var parallelism = section.GetValue("Parallelism", 2);
        var timeout = section.GetValue("TimeoutSeconds", 120);
        if (parallelism < 1 || timeout < 1)
        {
            throw new InvalidOperationException($"'{SectionName}:Parallelism' and '{SectionName}:TimeoutSeconds' must be positive.");
        }

        return new EmbeddingSettings(baseUrl.TrimEnd('/'), section["ApiKey"], model, parallelism, timeout, allowHttp);
    }
}
