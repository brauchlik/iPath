namespace iPath.Application.CaseAssist;

public enum ProviderKind
{
    OpenAi,
    Gemini,
    Fake,
}

// One entry of Ai:Providers:<name> after validation. ApiKey never leaves the adapter; ExtraBody is a JSON object text merged into every request.
// Timeout is the provider's own TimeoutSeconds (null: Ai:TimeoutSeconds); Unencrypted is plain http to a private-network address.
public sealed record AssistProviderOptions(
    string Name,
    ProviderKind Kind,
    Uri BaseUrl,
    string? ApiKey,
    string Model,
    bool StructuredOutput,
    bool Vision,
    string? ExtraBody,
    bool External,
    string? ThinkingLevel = null,
    TimeSpan? Timeout = null,
    bool Unencrypted = false)
{
    // Printing a record would list the key.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Name = ").Append(Name);
        return true;
    }
}

// The sizes and caps of the Ai section (defaults in AssistLimits.Default).
public sealed record AssistLimits(
    double MinConfidence,
    int MaxItems,
    int MaxTextChars,
    int MaxImages,
    int ImageEdge,
    TimeSpan Timeout,
    int DailyCalls,
    long DailyTokens,
    int MaxSiteCandidates,
    int ClassifyTokens = 400,
    int FillTokens = 1500)
{
    public static readonly AssistLimits Default = new(0.7, 80, 6000, 1, 768, TimeSpan.FromSeconds(60), 300, 1_500_000, 600);

    // A fill call needs this much of the request's time; with less the second step is skipped.
    public static readonly TimeSpan MinFillTime = TimeSpan.FromSeconds(5);
}
