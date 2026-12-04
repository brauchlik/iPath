using System.Text.Json.Nodes;

namespace iPath.Application.CaseAssist;

// Steps 1 to 3 of one request as a function: classify (body site and questionnaire), pick the form, fill it. No database (the forms of a site come
// through IAssistForms), no HTTP context, no audit; the caller writes the audit from Calls. Everything the model says is validated here
// (AssistValidator) and only what survives is returned.
internal static class CaseAssistCore
{
    public static async Task<AssistResult> SuggestAsync(AssistInput input, ICaseAssistModel model, AssistLimits limits, TimeProvider time, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        TimeSpan Remaining() => limits.Timeout - time.GetElapsedTime(started);
        var haystack = AssistValidator.Haystack(input.Case);
        var jpegs = model.AcceptsImages ? input.Jpegs : [];
        var dropped = new Dictionary<string, int>();
        var calls = new List<ModelCall>();

        string? site = null;
        Guid? picked = null;
        ModelAnswer? classified = null;
        var classifyDropped = 0;
        if (input.FillOnly is null && input.Sites.Count > 0)
        {
            var (prompt, schema) = AssistPrompts.Classify(input.Case, input.Sites, input.Forms);
            classified = await model.AskAsync(new ModelAsk(AssistPrompts.Instructions, prompt, jpegs, schema, limits.ClassifyTokens, Positive(Remaining())), ct);
            if (classified.Outcome == ModelOutcome.Ok)
            {
                site = AssistValidator.Site(classified.Json, input.Sites.Select(s => s.Code).ToHashSet(StringComparer.Ordinal), haystack, limits.MinConfidence, dropped);
                picked = AssistValidator.Form(classified.Json, input.Forms.Select(f => f.QuestionnaireId).ToList(), dropped);
            }

            classifyDropped = dropped.Values.Sum();
        }

        // The wizard's rule: the forms of the site in the order FormMatching gives (a sub-site walks up to its group code); one match is the form, several
        // need the model's valid pick, and without one the first is taken, the form the wizard shows by default.
        var forms = await input.FormSource.ForSiteAsync(site ?? input.SavedSite, ct);
        var form = input.FillOnly is { } only
            ? forms.FirstOrDefault(f => f.QuestionnaireId == only)
            : forms.Count == 1 ? forms[0] : forms.FirstOrDefault(f => f.QuestionnaireId == picked) ?? forms.FirstOrDefault();

        AssistForm? parsed = null;
        if (form is not null)
        {
            parsed = AssistForm.Parse(form.Name, form.Fhir, limits.MaxItems);
        }

        ModelAnswer? filled = null;
        Dictionary<string, JsonNode> answers = [];
        var fillDropped = 0;
        if (form is not null && parsed is { Questions.Count: > 0 } && classified?.Outcome is (null or ModelOutcome.Ok) && Remaining() >= AssistLimits.MinFillTime)
        {
            var (prompt, schema) = AssistPrompts.FillForm(input.Case, parsed);
            filled = await model.AskAsync(new ModelAsk(AssistPrompts.Instructions, prompt, jpegs, schema, limits.FillTokens, Positive(Remaining())), ct);
            if (filled.Outcome == ModelOutcome.Ok)
            {
                var before = dropped.Values.Sum();
                answers = AssistValidator.Fill(filled.Json, parsed, haystack, limits.MinConfidence, dropped);
                fillDropped = dropped.Values.Sum() - before;
            }
        }

        var response = parsed is not null && answers.Count > 0 ? AssistResponse.Build(parsed, answers) : null;
        var several = forms.Count > 1 && form is not null && input.FillOnly is null;
        var keptForm = response is not null || several;
        if (classified is not null)
        {
            calls.Add(Call(AssistStep.Classify, model, classified, jpegs.Count, site is not null, several, 0, classifyDropped));
        }

        if (filled is not null)
        {
            calls.Add(Call(AssistStep.Fill, model, filled, jpegs.Count, false, false, answers.Count, fillDropped));
        }

        return new AssistResult(site, keptForm ? form : null, response, calls, dropped);
    }

    private static ModelCall Call(AssistStep step, ICaseAssistModel model, ModelAnswer answer, int images, bool site, bool form, int kept, int dropped) =>
        new(step, model.Provider, model.Model, answer.ModelVersion, answer.InputTokens, answer.OutputTokens, images, answer.Elapsed, answer.Outcome, site, form, kept, dropped);

    private static TimeSpan Positive(TimeSpan span) => span < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : span;
}
