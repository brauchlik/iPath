using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace iPath.Infrastructure.CaseAssist;

// The "Ai" section: named providers (Ai:Providers:<name>:...) and the limits. Keys come from the environment (or an untracked file), never from the
// repository. A provider that is wrong in any way is left out with one warning that names it and a fixed reason (never a value); the host starts anyway.
public sealed record CaseAssistConfiguration(
    IReadOnlyList<AssistProviderOptions> Providers,
    string? DefaultProvider,
    AssistLimits Limits,
    IReadOnlyList<AssistProviderStatus> Status)
{
    public const string GeminiBaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    // The range of Ai:TimeoutSeconds and of a provider's own TimeoutSeconds.
    public const int MinTimeoutSeconds = 5;

    public const int MaxTimeoutSeconds = 120;

    public static CaseAssistConfiguration Read(IConfiguration configuration, bool fakeAllowed, ILogger? logger)
    {
        var section = configuration.GetSection("Ai");
        var allowPrivateHttp = Flag(section["AllowPrivateHttp"], false);
        var providers = new List<AssistProviderOptions>();
        var status = new List<AssistProviderStatus>();
        foreach (var child in section.GetSection("Providers").GetChildren())
        {
            var (options, problem) = ReadProvider(child, fakeAllowed, allowPrivateHttp);
            if (options is not null)
            {
                providers.Add(options);
                status.Add(new AssistProviderStatus(options.Name, KindName(options.Kind), options.Model, options.External, options.Unencrypted, true, null));
            }
            else
            {
                logger?.LogWarning("The case assist provider {Provider} is not used: {Reason}", child.Key, problem);
                status.Add(new AssistProviderStatus(child.Key, KnownKind(child["Kind"]), Shown(child["Model"]), true, false, false, problem));
            }
        }

        var defaults = AssistLimits.Default;
        var limits = new AssistLimits(
            Number(section["MinConfidence"], defaults.MinConfidence, 0, 1),
            (int)Number(section["MaxItems"], defaults.MaxItems, 1, 200),
            (int)Number(section["MaxTextChars"], defaults.MaxTextChars, 100, 50_000),
            (int)Number(section["MaxImages"], defaults.MaxImages, 0, 3),
            (int)Number(section["ImageEdge"], defaults.ImageEdge, 128, 2048),
            TimeSpan.FromSeconds(Number(section["TimeoutSeconds"], defaults.Timeout.TotalSeconds, MinTimeoutSeconds, MaxTimeoutSeconds)),
            (int)Number(section["DailyCalls"], defaults.DailyCalls, 1, 1_000_000),
            (long)Number(section["DailyTokens"], defaults.DailyTokens, 1, 1_000_000_000),
            (int)Number(section["MaxSiteCandidates"], defaults.MaxSiteCandidates, 50, 5000));
        var chosen = section["DefaultProvider"];
        var fallback = providers.FirstOrDefault(p => p.Name == chosen)?.Name ?? providers.FirstOrDefault()?.Name;
        return new CaseAssistConfiguration(providers, fallback, limits, status);
    }

    private static (AssistProviderOptions? Options, string? Problem) ReadProvider(IConfigurationSection section, bool fakeAllowed, bool allowPrivateHttp)
    {
        var name = section.Key;
        if (name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
        {
            return (null, "the name may hold letters, digits, - and _ only");
        }

        ProviderKind kind;
        switch (section["Kind"]?.Trim().ToLowerInvariant())
        {
            case "openai":
                kind = ProviderKind.OpenAi;
                break;
            case "gemini":
                kind = ProviderKind.Gemini;
                break;
            case "fake" when fakeAllowed:
                kind = ProviderKind.Fake;
                break;
            case "fake":
                return (null, "the fake provider is for development and tests only");
            default:
                return (null, "Kind must be openai or gemini");
        }

        var model = section["Model"]?.Trim();
        if (string.IsNullOrEmpty(model))
        {
            return (null, "Model is required");
        }

        var baseUrl = section["BaseUrl"]?.Trim();
        if (string.IsNullOrEmpty(baseUrl) && kind == ProviderKind.Gemini)
        {
            baseUrl = GeminiBaseUrl;
        }

        Uri uri;
        var unencrypted = false;
        if (kind == ProviderKind.Fake)
        {
            uri = new Uri("https://fake.example.org/v1");
        }
        else
        {
            var (checkedUri, plainHttp, urlProblem) = CheckBaseUrl(baseUrl, allowPrivateHttp);
            if (checkedUri is null)
            {
                return (null, urlProblem);
            }

            uri = new Uri(checkedUri.ToString().TrimEnd('/') + "/");
            unencrypted = plainHttp;
        }

        var key = ReadKey(section);
        if (kind == ProviderKind.Gemini && string.IsNullOrEmpty(key))
        {
            return (null, "the Gemini provider needs an ApiKey or ApiKeyFile");
        }

        var extra = section["ExtraBody"]?.Trim();
        if (!string.IsNullOrEmpty(extra))
        {
            try
            {
                if (JsonNode.Parse(extra) is not JsonObject)
                {
                    return (null, "ExtraBody must be a JSON object");
                }
            }
            catch (JsonException)
            {
                return (null, "ExtraBody must be a JSON object");
            }
        }

        TimeSpan? timeout = null;
        if (section["TimeoutSeconds"] is { Length: > 0 } seconds)
        {
            if (!double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < MinTimeoutSeconds || value > MaxTimeoutSeconds)
            {
                return (null, $"TimeoutSeconds must be {MinTimeoutSeconds} to {MaxTimeoutSeconds}");
            }

            timeout = TimeSpan.FromSeconds(value);
        }

        // A provider counts as outside the organisation unless it says External=false; Gemini always is.
        var external = kind == ProviderKind.Gemini || (kind == ProviderKind.Fake ? Flag(section["External"], false) : Flag(section["External"], true));
        return (new AssistProviderOptions(
            name,
            kind,
            uri,
            key,
            model,
            Flag(section["StructuredOutput"], true),
            Flag(section["Vision"], kind == ProviderKind.Gemini),
            string.IsNullOrEmpty(extra) ? null : extra,
            external,
            section["Thinking"]?.Trim() is { Length: > 0 } level ? level : null,
            timeout,
            unencrypted), null);
    }

    // The file wins; read once at startup. An unreadable file means no key.
    private static string? ReadKey(IConfigurationSection section)
    {
        if (section["ApiKeyFile"] is { Length: > 0 } file)
        {
            try
            {
                return File.ReadAllText(file).Trim() is { Length: > 0 } fromFile ? fromFile : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        return section["ApiKey"] is { Length: > 0 } key ? key.Trim() : null;
    }

    // The one rule for a provider's address (the table is in the tests). https always. http only to a loopback address, or, with
    // Ai:AllowPrivateHttp, to a private-network one: RFC 1918, link-local, unique-local IPv6, a ".local" name or a single-label name (names are not
    // resolved). Never http to a public address. Unencrypted is true for http that leaves the machine. The problem is a fixed text.
    public static (Uri? Uri, bool Unencrypted, string? Problem) CheckBaseUrl(string? text, bool allowPrivateHttp)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed) || !string.IsNullOrEmpty(parsed.UserInfo) || !string.IsNullOrEmpty(parsed.Query) || !string.IsNullOrEmpty(parsed.Fragment)
            || parsed.Scheme is not ("http" or "https"))
        {
            return (null, false, "BaseUrl must be an http(s) address without user name, query or fragment");
        }

        if (parsed.Scheme == Uri.UriSchemeHttps)
        {
            return (parsed, false, null);
        }

        if (IsLoopback(parsed))
        {
            return (parsed, false, null);
        }

        if (!IsPrivateNetwork(parsed))
        {
            return (null, false, "BaseUrl uses http to a public address; use https");
        }

        return allowPrivateHttp
            ? (parsed, true, null)
            : (null, false, "BaseUrl uses http to a private network; set Ai__AllowPrivateHttp=true to allow it, or use https");
    }

    private static bool IsLoopback(Uri uri) => uri.IsLoopback || (IPAddress.TryParse(uri.DnsSafeHost, out var address) && IPAddress.IsLoopback(address));

    private static bool IsPrivateNetwork(Uri uri)
    {
        if (IPAddress.TryParse(uri.DnsSafeHost, out var address))
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                var b = address.GetAddressBytes();
                return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
            }

            return address.IsIPv6LinkLocal || (address.GetAddressBytes()[0] & 0xFE) == 0xFC;
        }

        var host = uri.DnsSafeHost.TrimEnd('.');
        return host.Length > 0 && (!host.Contains('.') || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase));
    }

    private static string KindName(ProviderKind kind) => kind switch
    {
        ProviderKind.OpenAi => "openai",
        ProviderKind.Gemini => "gemini",
        _ => "fake",
    };

    // What the admin list may show of a provider that is not used: a known kind name, and the model name cut short.
    private static string? KnownKind(string? text) => text?.Trim().ToLowerInvariant() is "openai" or "gemini" ? text.Trim().ToLowerInvariant() : null;

    private static string? Shown(string? text) => text?.Trim() is { Length: > 0 } value ? (value.Length > 80 ? value[..80] : value) : null;

    private static bool Flag(string? text, bool fallback) => bool.TryParse(text, out var value) ? value : fallback;

    private static double Number(string? text, double fallback, double min, double max) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max ? value : fallback;
}
