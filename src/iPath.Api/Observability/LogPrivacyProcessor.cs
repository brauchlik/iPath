using OpenTelemetry;
using OpenTelemetry.Logs;

namespace iPath.Api.Observability;

// The OpenTelemetry counterpart of MessagePayloadRedactor, and the second privacy gate of this provider: the Serilog
// enricher does not see its records. Exception text and stack traces can hold user input, so only the exception type
// leaves the process (as exception.type, the attribute name the OTLP exporter would have written itself).
public sealed class LogPrivacyProcessor : BaseProcessor<LogRecord>
{
    public const string ExceptionTypeAttribute = "exception.type";

    public override void OnEnd(LogRecord data)
    {
        var exception = data.Exception;
        var redactPayload = data.Body == MessagePayload.WolverineInvocationFailedTemplate;
        if (exception is null && !redactPayload)
        {
            return;
        }

        var attributes = new List<KeyValuePair<string, object?>>(data.Attributes?.Count ?? 0);
        foreach (var (key, value) in data.Attributes ?? [])
        {
            attributes.Add(redactPayload && key == MessagePayload.MessageProperty
                ? new(key, MessagePayload.TypeNameOf(value))
                : new(key, value));
        }

        if (exception is not null)
        {
            attributes.Add(new(ExceptionTypeAttribute, exception.GetType().FullName));
            data.Exception = null;
        }

        data.Attributes = attributes;
    }
}
