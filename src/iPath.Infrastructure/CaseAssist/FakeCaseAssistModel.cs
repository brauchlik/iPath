using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;

namespace iPath.Infrastructure.CaseAssist;

// Kind=fake, for the Development environment and the tests: no network. A test scripts the answers; without a script every property is answered
// null (an abstaining model).
public sealed class FakeCaseAssistScript
{
    private readonly object gate = new();
    private readonly List<ModelAsk> asks = [];

    public Func<ModelAsk, ModelAnswer>? Respond { get; set; }

    public IReadOnlyList<ModelAsk> Asks
    {
        get
        {
            lock (gate)
            {
                return [.. asks];
            }
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            asks.Clear();
        }

        Respond = null;
    }

    internal ModelAnswer Next(ModelAsk ask)
    {
        lock (gate)
        {
            asks.Add(ask);
        }

        if (Respond is { } respond)
        {
            return respond(ask);
        }

        var nothing = new JsonObject();
        foreach (var (name, _) in ask.Schema["properties"] as JsonObject ?? [])
        {
            nothing[name] = null;
        }

        return new ModelAnswer(ModelOutcome.Ok, nothing, 10, 5, "fake-1", TimeSpan.Zero);
    }
}

public sealed class FakeCaseAssistModel(AssistProviderOptions options, FakeCaseAssistScript script) : ICaseAssistModel
{
    public string Provider => options.Name;

    public string Model => options.Model;

    public bool External => options.External;

    public bool AcceptsImages => options.Vision;

    public TimeSpan? Timeout => options.Timeout;

    public Task<ModelAnswer> AskAsync(ModelAsk ask, CancellationToken ct) => Task.FromResult(script.Next(ask));
}
