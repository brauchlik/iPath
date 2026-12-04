using Serilog.Core;
using Serilog.Events;

namespace iPath.Api.Observability;

// When an inline invocation fails, Wolverine logs "Invocation of {Message} failed!" with the whole message, i.e.
// user input. Wolverine has no option to log only the type (its FailureLogLevel also governs the type-only
// failure log of queued messages), so the property is replaced here, once, for every sink.
public sealed class MessagePayloadRedactor : ILogEventEnricher
{
    public const string WolverineInvocationFailedTemplate = MessagePayload.WolverineInvocationFailedTemplate;

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        if (logEvent.MessageTemplate.Text != WolverineInvocationFailedTemplate
            || !logEvent.Properties.TryGetValue(MessagePayload.MessageProperty, out var message))
        {
            return;
        }

        logEvent.AddOrUpdateProperty(new LogEventProperty(MessagePayload.MessageProperty, new ScalarValue(TypeNameOf(message))));
    }

    private static string TypeNameOf(LogEventPropertyValue value) => value switch
    {
        ScalarValue { Value: { } scalar } => MessagePayload.TypeNameOf(scalar),
        StructureValue { TypeTag: { } typeTag } => typeTag,
        _ => "(redacted)",
    };
}
