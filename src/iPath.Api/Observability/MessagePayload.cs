using System.Text.RegularExpressions;

namespace iPath.Api.Observability;

// One implementation for every log pipeline: Serilog (MessagePayloadRedactor) and the OpenTelemetry log provider.
public static partial class MessagePayload
{
    public const string WolverineInvocationFailedTemplate = "Invocation of {Message} failed!";

    public const string MessageProperty = "Message";

    public static string TypeNameOf(object? value) => value switch
    {
        string text => LeadingTypeName().Match(text).Value is { Length: > 0 } name ? name : "(redacted)",
        { } other => other.GetType().FullName ?? other.GetType().Name,
        _ => "(redacted)",
    };

    // A record renders as "TypeName { Property = value, ... }"; keep only the type name.
    [GeneratedRegex(@"^[\w.`+]+")]
    private static partial Regex LeadingTypeName();
}
