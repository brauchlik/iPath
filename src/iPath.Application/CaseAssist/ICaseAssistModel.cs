using System.Text.Json.Nodes;

namespace iPath.Application.CaseAssist;

public enum ModelOutcome
{
    Ok,
    Timeout,
    RateLimited,
    Unavailable,
    Refused,
    Unusable,
}

// Prompt: the user message (the case and the lists). Schema: the JSON schema of the answer (the subset every adapter accepts).
public sealed record ModelAsk(
    string Instructions,
    string Prompt,
    IReadOnlyList<ReadOnlyMemory<byte>> Jpegs,
    JsonObject Schema,
    int MaxOutputTokens,
    TimeSpan Timeout);

public sealed record ModelAnswer(ModelOutcome Outcome, JsonNode? Json, int InputTokens, int OutputTokens, string? ModelVersion, TimeSpan Elapsed)
{
    public static ModelAnswer Failed(ModelOutcome outcome, TimeSpan elapsed) => new(outcome, null, 0, 0, null, elapsed);
}

// One configured provider with its model. Adapters keep error bodies out of everything: a body may echo the case text.
public interface ICaseAssistModel
{
    string Provider { get; }

    string Model { get; }

    // True for any provider outside the organisation's own network: it is called only while "Allow external AI providers" is on.
    bool External { get; }

    bool AcceptsImages { get; }

    // The provider's own time budget for one request; null takes Ai:TimeoutSeconds.
    TimeSpan? Timeout => null;

    Task<ModelAnswer> AskAsync(ModelAsk ask, CancellationToken ct);
}

public sealed record AssistProviderInfo(string Name, string Model, bool External);

// One line of the admin's read-only list: every provider that is configured, usable or not. Problem is a fixed text (never a value of the
// configuration) saying why a provider is not used; Unencrypted is plain http to a private-network address. No key, no address.
public sealed record AssistProviderStatus(string Name, string? Kind, string? Model, bool External, bool Unencrypted, bool Usable, string? Problem);

// The configured providers that can be used (a provider with a bad address or without its key is not listed).
public interface ICaseAssistModels
{
    IReadOnlyList<AssistProviderInfo> Usable { get; }

    // Every configured provider in the order of the configuration, with the reason when it is not used.
    IReadOnlyList<AssistProviderStatus> Configured { get; }

    // Ai:DefaultProvider, else the first usable one; null when none is usable.
    string? DefaultProvider { get; }

    ICaseAssistModel? Find(string name);
}
