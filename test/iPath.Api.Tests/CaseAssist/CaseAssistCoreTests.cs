using System.Text.Json.Nodes;
using iPath.Application.CaseAssist;
using iPath.Infrastructure.CaseAssist;
using Microsoft.Extensions.Time.Testing;

namespace iPath.Api.Tests.CaseAssist;

// AI1a: the pure function (classify, pick the form, fill) and the v4 validation table, with a scripted model and no network.
public sealed class CaseAssistCoreTests
{
    private const string Text = "Pigmented lesion on the left forearm, 8 mm, growing since 2023. No ulceration.";

    private static readonly AssistCase Case = new("Forearm lesion", "excision planned", "Histology", Text);

    private static readonly Guid FormA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid FormB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // size (integer), type (choice), multi (choice, repeats), grade (choice, only if type = malignant), qty (quantity), when (date), flag (boolean),
    // note (text), a group with one inner string, and items that are never offered.
    private const string Fhir = """
        {"resourceType":"Questionnaire","id":"f","title":"Skin","item":[
          {"linkId":"size","text":"Size in mm","type":"integer"},
          {"linkId":"type","text":"Lesion type","type":"choice","answerOption":[
            {"valueCoding":{"system":"urn:x","code":"benign","display":"Benign"}},
            {"valueCoding":{"system":"urn:x","code":"malignant","display":"Malignant"}}]},
          {"linkId":"multi","text":"Features","type":"choice","repeats":true,"answerOption":[{"valueString":"ulcerated"},{"valueString":"pigmented"}]},
          {"linkId":"grade","text":"Grade","type":"choice","enableWhen":[{"question":"type","operator":"=","answerCoding":{"code":"malignant"}}],"answerOption":[{"valueString":"low"},{"valueString":"high"}]},
          {"linkId":"qty","text":"Diameter","type":"quantity","extension":[{"url":"http://hl7.org/fhir/StructureDefinition/questionnaire-unitOption","valueCoding":{"system":"http://unitsofmeasure.org","code":"mm","display":"mm"}}]},
          {"linkId":"when","text":"First noticed","type":"date"},
          {"linkId":"flag","text":"Itching","type":"boolean"},
          {"linkId":"note","text":"Remarks","type":"text"},
          {"linkId":"g1","text":"Clinical","type":"group","item":[{"linkId":"inner","text":"Site detail","type":"string"}]},
          {"linkId":"file","text":"Picture","type":"attachment"},
          {"linkId":"vs","text":"From a value set","type":"choice","answerValueSet":"http://example.org/vs"},
          {"linkId":"ro","text":"Calculated","type":"integer","readOnly":true},
          {"linkId":"case-type","text":"Case type","type":"string"},
          {"linkId":"dep","text":"Depends on an item that is not offered","type":"string","enableWhen":[{"question":"file","operator":"exists","answerBoolean":true}]}
        ]}
        """;

    private static readonly SiteCandidate[] Sites = [new("C92", "Sample site two"), new("C92.0", "Sample site two, part zero"), new("C92.1", "Sample site two, part one"), new("C93", "Sample site three")];

    private static FormCandidate Form(Guid id, string name = "Skin form") => new(id, Guid.NewGuid(), name, ["C92"], Fhir);

    private sealed class SiteForms(Func<string?, IReadOnlyList<FormCandidate>> forms) : IAssistForms
    {
        public List<string?> Asked { get; } = [];

        public Task<IReadOnlyList<FormCandidate>> ForSiteAsync(string? site, CancellationToken ct)
        {
            Asked.Add(site);
            return Task.FromResult(forms(site));
        }
    }

    private static (FakeCaseAssistModel Model, FakeCaseAssistScript Script) Fake(bool vision = false)
    {
        var script = new FakeCaseAssistScript();
        var options = new AssistProviderOptions("fake", ProviderKind.Fake, new Uri("https://fake.example.org/v1/"), null, "fake-model", true, vision, null, false);
        return (new FakeCaseAssistModel(options, script), script);
    }

    private static AssistInput Input(SiteForms source, IReadOnlyList<FormCandidate>? all = null, string? saved = null, Guid? fillOnly = null, AssistCase? @case = null) =>
        new(@case ?? Case, Sites, all ?? [Form(FormA)], source, saved, [], fillOnly);

    private static Task<AssistResult> RunAsync(AssistInput input, FakeCaseAssistModel model, AssistLimits? limits = null, TimeProvider? time = null) =>
        CaseAssistCore.SuggestAsync(input, model, limits ?? AssistLimits.Default, time ?? new FakeTimeProvider(), CancellationToken.None);

    private static ModelAnswer Ok(string json, int tokensIn = 100, int tokensOut = 20) => new(ModelOutcome.Ok, JsonNode.Parse(json), tokensIn, tokensOut, "fake-1.2", TimeSpan.FromMilliseconds(40));

    private static string Classify(string code, double confidence, string evidence, Guid? form) =>
        $$"""{"bodySite":{"code":"{{code}}","confidence":{{confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"evidence":"{{evidence}}"},"questionnaireId":{{(form is null ? "null" : $"\"{form}\"")}}}""";

    private static string Filled(params (string Question, string Value, double Confidence, string Evidence)[] answers) =>
        "{" + string.Join(",", answers.Select(a => $$"""\"{{a.Question}}\":{"value":{{a.Value}},"confidence":{{a.Confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"evidence":"{{a.Evidence}}"}""".Replace("\\\"", "\""))) + "}";

    // The questions as numbered in the prompt: size q1, type q2, multi q3, grade q4, qty q5, when q6, flag q7, note q8, inner q9 (attachment, value set, read-only,
    // case-type and the dependent item are not offered).

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_ClassifyThenFill_ReturnsSiteFormAndNestedResponse_WithOneCallEach()
    {
        var (model, script) = Fake();
        var forms = new SiteForms(_ => [Form(FormA), Form(FormB, "Other form")]);
        script.Respond = ask => ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal)
            ? Ok(Classify("C92.1", 0.95, "left forearm", FormB))
            : Ok(Filled(("q1", "8", 0.9, "8 mm"), ("q2", "\"malignant\"", 0.9, "growing since 2023"), ("q3", "[\"pigmented\"]", 0.8, "Pigmented lesion"), ("q4", "\"high\"", 0.8, "growing since 2023"),
                ("q5", "{\"number\":8,\"unit\":\"mm\"}", 0.9, "8 mm"), ("q6", "\"2023-01-01\"", 0.8, "since 2023"), ("q9", "\"left forearm\"", 0.9, "left forearm")));

        var result = await RunAsync(Input(forms, [Form(FormA), Form(FormB, "Other form")]), model);

        result.BodySite.Should().Be("C92.1");
        result.Form!.QuestionnaireId.Should().Be(FormB);
        result.Calls.Select(c => (c.Step, c.Outcome, c.InputTokens, c.OutputTokens, c.ModelVersion)).Should().Equal(
            (AssistStep.Classify, ModelOutcome.Ok, 100, 20, "fake-1.2"),
            (AssistStep.Fill, ModelOutcome.Ok, 100, 20, "fake-1.2"));
        result.Calls[0].KeptSite.Should().BeTrue();
        result.Calls[1].KeptAnswers.Should().Be(7);
        forms.Asked.Should().Equal("C92.1");
        var response = result.Response!;
        response["resourceType"]!.GetValue<string>().Should().Be("QuestionnaireResponse");
        var items = response["item"]!.AsArray();
        items.Select(i => i!["linkId"]!.GetValue<string>()).Should().Equal("size", "type", "multi", "grade", "qty", "when", "g1");
        items[0]!["answer"]![0]!["valueInteger"]!.GetValue<long>().Should().Be(8);
        items[1]!["answer"]![0]!["valueCoding"]!["code"]!.GetValue<string>().Should().Be("malignant");
        items[2]!["answer"]![0]!["valueString"]!.GetValue<string>().Should().Be("pigmented");
        items[4]!["answer"]![0]!["valueQuantity"]!.ToJsonString().Should().Be("""{"value":8,"unit":"mm","system":"http://unitsofmeasure.org","code":"mm"}""");
        items[5]!["answer"]![0]!["valueDate"]!.GetValue<string>().Should().Be("2023-01-01");
        items[6]!["item"]![0]!["linkId"]!.GetValue<string>().Should().Be("inner");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_NoFormForTheSite_FillIsSkipped_OneCallOnly()
    {
        var (model, script) = Fake();
        script.Respond = _ => Ok(Classify("C92", 0.9, "left forearm", null));

        var result = await RunAsync(Input(new SiteForms(_ => [])), model);

        result.BodySite.Should().Be("C92");
        result.Form.Should().BeNull();
        result.Response.Should().BeNull();
        script.Asks.Should().ContainSingle();
    }

    // The case of a real run: the model names a sub-site and no form. The forms are asked for the sub-site (FormMatching walks up to the group
    // code the form is linked for), and with several matches the first, the wizard's default, is filled.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_SubSiteWithSeveralFormsAtItsGroupCode_AndNoPick_FillsTheFirstOfTheWizardsOrder()
    {
        var (model, script) = Fake();
        script.Respond = ask => ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal) ? Ok(Classify("C92.1", 0.95, "left forearm", null)) : Ok(Filled(("q1", "8", 0.9, "8 mm")));
        var forms = new SiteForms(site => site == "C92.1" ? [Form(FormB), Form(FormA)] : []);

        var result = await RunAsync(Input(forms, [Form(FormA), Form(FormB)]), model);

        forms.Asked.Should().Equal("C92.1");
        result.BodySite.Should().Be("C92.1");
        result.Form!.QuestionnaireId.Should().Be(FormB);
        result.Response.Should().NotBeNull();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_OneFormMatches_ItIsFilledWhateverTheModelPicked_SeveralTakeAValidPickElseTheFirst()
    {
        var (model, script) = Fake();
        script.Respond = ask => ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal) ? Ok(Classify("C92", 0.9, "left forearm", FormB)) : Ok(Filled(("q1", "8", 0.9, "8 mm")));

        var one = await RunAsync(Input(new SiteForms(_ => [Form(FormA)])), model);
        var several = await RunAsync(Input(new SiteForms(_ => [Form(FormA), Form(FormB)]), [Form(FormA), Form(FormB)]), model);
        script.Respond = ask => ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal) ? Ok(Classify("C92", 0.9, "left forearm", Guid.NewGuid())) : Ok(Filled(("q1", "8", 0.9, "8 mm")));
        var invalidPick = await RunAsync(Input(new SiteForms(_ => [Form(FormA), Form(FormB)]), [Form(FormA), Form(FormB)]), model);

        one.Form!.QuestionnaireId.Should().Be(FormA);
        one.Response.Should().NotBeNull();
        several.Form!.QuestionnaireId.Should().Be(FormB);
        invalidPick.Form!.QuestionnaireId.Should().Be(FormA, "the wizard shows the first form of the site by default");
        invalidPick.Response.Should().NotBeNull();
        invalidPick.Dropped.Should().ContainKey("form_not_in_list").WhoseValue.Should().Be(1);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_FillOnly_SkipsClassify_AndModelFailureEndsTheRequestWithoutAFill()
    {
        var (model, script) = Fake();
        script.Respond = _ => Ok(Filled(("q1", "8", 0.9, "8 mm")));
        var only = await RunAsync(Input(new SiteForms(_ => [Form(FormA), Form(FormB)]), fillOnly: FormB, saved: "C92"), model);
        script.Reset();
        script.Respond = _ => ModelAnswer.Failed(ModelOutcome.Unavailable, TimeSpan.FromMilliseconds(5));
        var failed = await RunAsync(Input(new SiteForms(_ => [Form(FormA)])), model);

        only.Calls.Should().ContainSingle().Which.Step.Should().Be(AssistStep.Fill);
        only.Form!.QuestionnaireId.Should().Be(FormB);
        failed.Calls.Should().ContainSingle().Which.Outcome.Should().Be(ModelOutcome.Unavailable);
        failed.BodySite.Should().BeNull();
        script.Asks.Should().ContainSingle("a failed classify is not followed by a fill");
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_LessThanFiveSecondsLeft_FillIsSkipped()
    {
        var (model, script) = Fake();
        var time = new FakeTimeProvider();
        script.Respond = _ =>
        {
            time.Advance(TimeSpan.FromSeconds(56));
            return Ok(Classify("C92", 0.9, "left forearm", null));
        };

        var result = await RunAsync(Input(new SiteForms(_ => [Form(FormA)])), model, time: time);

        result.BodySite.Should().Be("C92");
        result.Response.Should().BeNull();
        script.Asks.Should().ContainSingle();
    }

    // The v4 prompt: title, subtitle, case type and text always go in; the lists too; a brace in the case text is not a placeholder.
    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_Prompts_CarryTitleSubtitleCaseTypeAndText_AndTheLists_ButNoPlaceholderLeft()
    {
        var (model, script) = Fake();
        var tricky = Case with { Text = "Lesion {sites} and {questions} on the arm." };
        script.Respond = ask => ask.Prompt.StartsWith("Task: choose", StringComparison.Ordinal) ? Ok(Classify("C92", 0.9, "on the arm", null)) : Ok(Filled());

        await RunAsync(Input(new SiteForms(_ => [Form(FormA, "Skin form")]), [Form(FormA, "Skin form")], @case: tricky), model);

        var classify = script.Asks[0];
        classify.Instructions.Should().StartWith("You help fill a telemedicine case form.");
        classify.Prompt.Should().Contain("Forearm lesion").And.Contain("excision planned").And.Contain("Histology").And.Contain("Lesion {sites} and {questions} on the arm.");
        classify.Prompt.Should().Contain("C92.1 - Sample site two, part one").And.Contain($"{FormA} - Skin form - C92");
        classify.Prompt.Should().NotContain("{title}").And.NotContain("{subtitle}").And.NotContain("{casetype}").And.NotContain("{forms}");
        classify.Schema["properties"]!["bodySite"]!["properties"]!["code"]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()).Should().Equal("C92", "C92.0", "C92.1", "C93");
        classify.MaxOutputTokens.Should().Be(400);
        var fill = script.Asks[1];
        fill.Prompt.Should().Contain("Task: fill the questionnaire \"Skin form\"");
        fill.Prompt.Should().Contain("q1 - Size in mm - whole number")
            .And.Contain("q2 - Lesion type - one of: benign (Benign); malignant (Malignant)")
            .And.Contain("q3 - Features - list, any of: ulcerated; pigmented")
            .And.Contain("q4 - Grade - one of: low; high [only if q2 = malignant]")
            .And.Contain("q5 - Diameter - quantity, units: mm")
            .And.Contain("q6 - First noticed - date yyyy-mm-dd")
            .And.Contain("q9 - Clinical > Site detail - short text");
        fill.Prompt.Should().NotContain("Picture").And.NotContain("From a value set").And.NotContain("Calculated").And.NotContain("Case type -").And.NotContain("Depends on an item");
        fill.Schema["required"]!.AsArray().Should().HaveCount(9);
        fill.MaxOutputTokens.Should().Be(1500);
    }

    public static TheoryData<string, string, double, string, string?, string?> SiteRows() => new()
    {
        // name, code, confidence, evidence, expected site, dropped reason
        { "exact code with a quote", "C92.1", 0.9, "left forearm", "C92.1", null },
        { "group code accepted", "C92", 0.75, "Pigmented lesion", "C92", null },
        { "quote may differ in case and spacing", "C92", 0.9, "LEFT   forearm", "C92", null },
        { "quote may come from the title", "C93", 0.9, "forearm lesion", "C93", null },
        { "confidence below 0.7", "C92.1", 0.69, "left forearm", null, "site_low_confidence" },
        { "evidence not in the input", "C92.1", 0.95, "right foot", null, "site_no_evidence" },
        { "empty evidence", "C92.1", 0.95, " ", null, "site_no_evidence" },
        { "code outside the offered list", "C44.6", 0.95, "left forearm", null, "site_not_in_set" },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(SiteRows))]
    public async Task Suggest_SiteValidation_Table(string name, string code, double confidence, string evidence, string? expected, string? reason)
    {
        _ = name;
        var (model, script) = Fake();
        script.Respond = _ => Ok(Classify(code, confidence, evidence, null));

        var result = await RunAsync(Input(new SiteForms(_ => [])), model);

        result.BodySite.Should().Be(expected);
        result.Dropped.Keys.Should().BeEquivalentTo(reason is null ? [] : new[] { reason });
    }

    public static TheoryData<string, string, string?, int> FillRows() => new()
    {
        // name, the model's answers, the dropped reason (null: nothing dropped), how many answers are kept
        { "right value with a quote", Filled(("q1", "8", 0.9, "8 mm")), null, 1 },
        { "confidence below 0.7", Filled(("q1", "8", 0.6, "8 mm")), "answer_low_confidence", 0 },
        { "evidence not in the input", Filled(("q1", "8", 0.9, "twelve millimetres")), "answer_no_evidence", 0 },
        { "integer given as a fraction", Filled(("q1", "8.5", 0.9, "8 mm")), "answer_wrong_type_or_option", 0 },
        { "integer given as text", Filled(("q1", "\"8\"", 0.9, "8 mm")), "answer_wrong_type_or_option", 0 },
        { "choice value outside the enum", Filled(("q2", "\"borderline\"", 0.9, "growing since 2023")), "answer_wrong_type_or_option", 0 },
        { "list value with one outside the enum", Filled(("q3", "[\"pigmented\",\"crusted\"]", 0.9, "Pigmented lesion")), "answer_wrong_type_or_option", 0 },
        { "unit outside the offered units", Filled(("q5", "{\"number\":8,\"unit\":\"km\"}", 0.9, "8 mm")), "answer_wrong_type_or_option", 0 },
        { "date that does not exist", Filled(("q6", "\"2023-13-45\"", 0.9, "since 2023")), "answer_wrong_type_or_option", 0 },
        { "enableWhen violated: grade with type benign", Filled(("q2", "\"benign\"", 0.9, "No ulceration"), ("q4", "\"high\"", 0.9, "growing since 2023")), "answer_enablewhen_not_met", 1 },
        { "enableWhen violated: grade without any type", Filled(("q4", "\"high\"", 0.9, "growing since 2023")), "answer_enablewhen_not_met", 0 },
        { "enableWhen met", Filled(("q2", "\"malignant\"", 0.9, "growing since 2023"), ("q4", "\"high\"", 0.9, "growing since 2023")), null, 2 },
        { "boolean", Filled(("q7", "true", 0.9, "growing")), null, 1 },
    };

    [Theory(Timeout = TestTimeouts.Flow)]
    [MemberData(nameof(FillRows))]
    public async Task Suggest_FillValidation_Table(string name, string answers, string? reason, int kept)
    {
        _ = name;
        var (model, script) = Fake();
        script.Respond = _ => Ok(answers);

        var result = await RunAsync(Input(new SiteForms(_ => [Form(FormA)]), fillOnly: FormA, saved: "C92"), model);

        result.Dropped.Keys.Should().BeEquivalentTo(reason is null ? [] : new[] { reason });
        result.Calls.Single().KeptAnswers.Should().Be(kept);
        (result.Response is not null).Should().Be(kept > 0);
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public async Task Suggest_DuplicateOrUnknownAnswerKeys_AreIgnored_NullValuesAreNotAnswers()
    {
        var (model, script) = Fake();
        script.Respond = _ => Ok("""{"q1":{"value":null,"confidence":0.9,"evidence":"8 mm"},"q2":null,"q99":{"value":1,"confidence":0.9,"evidence":"8 mm"}}""");

        var result = await RunAsync(Input(new SiteForms(_ => [Form(FormA)]), fillOnly: FormA, saved: "C92"), model);

        result.Response.Should().BeNull();
        result.Dropped.Should().BeEmpty();
    }

    [Fact(Timeout = TestTimeouts.Flow)]
    public void Parse_ConditionOnAnItemThatIsNotOffered_ItemIsLeftOut_AndQuestionsAreNumberedFromOne()
    {
        var form = AssistForm.Parse("Skin", Fhir, 80)!;

        form.Questions.Select(q => (q.Id, q.LinkId)).Should().Equal(("q1", "size"), ("q2", "type"), ("q3", "multi"), ("q4", "grade"), ("q5", "qty"), ("q6", "when"), ("q7", "flag"), ("q8", "note"), ("q9", "inner"));
        AssistForm.Parse("Skin", Fhir, 3)!.Questions.Select(q => q.LinkId).Should().Equal("size", "type", "multi");
        AssistForm.Parse("Skin", "not json", 80).Should().BeNull();
    }
}
