using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace iPath.Api.Observability;

// Outgoing calls (Google sign-in) must not carry what an anonymous client put into the request: baggage and tracestate.
// Only traceparent is written; nothing is read into baggage. Both propagator hooks are process-global: the OpenTelemetry
// one (Propagators.DefaultTextMapPropagator) and the runtime's (DistributedContextPropagator.Current), which HttpClient uses.
public static class TracePropagation
{
    public const string TraceParent = "traceparent";

    public static void TraceParentOnly()
    {
        Sdk.SetDefaultTextMapPropagator(new TraceParentTextMapPropagator());
        DistributedContextPropagator.Current = new TraceParentContextPropagator();
    }

    private sealed class TraceParentTextMapPropagator : TextMapPropagator
    {
        private readonly TraceContextPropagator _inner = new();

        public override ISet<string> Fields { get; } = new HashSet<string> { TraceParent };

        public override PropagationContext Extract<T>(PropagationContext context, T carrier, Func<T, string, IEnumerable<string>?> getter) =>
            new(_inner.Extract(context, carrier, getter).ActivityContext, default);

        public override void Inject<T>(PropagationContext context, T carrier, Action<T, string, string> setter)
        {
            var written = new Dictionary<string, string>();
            _inner.Inject(context, written, static (c, k, v) => c[k] = v);
            if (written.TryGetValue(TraceParent, out var value))
            {
                setter(carrier, TraceParent, value);
            }
        }
    }

    private sealed class TraceParentContextPropagator : DistributedContextPropagator
    {
        private readonly DistributedContextPropagator _inner = CreateDefaultPropagator();

        public override IReadOnlyCollection<string> Fields { get; } = [TraceParent];

        public override void Inject(Activity? activity, object? carrier, PropagatorSetterCallback? setter)
        {
            if (setter is null)
            {
                return;
            }

            string? value = null;
            _inner.Inject(activity, carrier, (_, name, v) =>
            {
                if (name == TraceParent)
                {
                    value = v;
                }
            });
            if (value is not null)
            {
                setter(carrier, TraceParent, value);
            }
        }

        public override void ExtractTraceIdAndState(object? carrier, PropagatorGetterCallback? getter, out string? traceId, out string? traceState)
        {
            _inner.ExtractTraceIdAndState(carrier, getter, out traceId, out _);
            traceState = null;
        }

        public override IEnumerable<KeyValuePair<string, string?>>? ExtractBaggage(object? carrier, PropagatorGetterCallback? getter) => null;
    }
}
