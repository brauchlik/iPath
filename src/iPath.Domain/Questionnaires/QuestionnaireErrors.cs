using iPath.Domain.Common;

namespace iPath.Domain.Questionnaires;

public static class QuestionnaireErrors
{
    public static readonly Error NotFound = Error.NotFound("Questionnaire.NotFound", "The questionnaire was not found.");

    public static readonly Error VersionNotFound = Error.NotFound("Questionnaire.VersionNotFound", "The questionnaire has no such version.");

    public static readonly Error FileRequired = Error.Validation("Questionnaire.FileRequired", "file", "Upload a .json file.");

    public static Error TooLarge(long maxBytes) => Error.PayloadTooLarge(
        "Questionnaire.TooLarge",
        $"The file is larger than {maxBytes} bytes.",
        new Dictionary<string, object?> { ["maxBytes"] = maxBytes });

    public static readonly Error NotJson = Error.Validation("Questionnaire.NotJson", "file", "The file is not valid JSON (or is nested too deeply).");

    public static readonly Error NotAQuestionnaire =
        Error.Validation("Questionnaire.NotAQuestionnaire", "file", "The file is not a FHIR Questionnaire (resourceType must be \"Questionnaire\").");

    public static readonly Error IdMissing = Error.Validation("Questionnaire.IdMissing", "file", "The file has no \"id\".");

    public static readonly Error ItemMissing = Error.Validation("Questionnaire.ItemMissing", "file", "The file has no \"item\" array.");

    public static readonly Error FhirIdInvalid = Error.Validation(
        "Questionnaire.FhirIdInvalid",
        "fhirId",
        $"The FHIR id must be 1 to {Questionnaire.FhirIdMaxLength} characters: lower-case letters a-z, digits, '-' and '.' (no underscore, as in FHIR).");

    public static readonly Error FhirIdTaken =
        Error.Conflict("Questionnaire.FhirIdTaken", "A questionnaire with this FHIR id exists; upload the file as a new version of it.");

    public static Error FhirIdMismatch(string fileId, string fhirId) => new(
        ErrorType.Conflict,
        "Questionnaire.FhirIdMismatch",
        $"The file has the id '{fileId}', but this questionnaire is '{fhirId}'. Import anyway to change the id in the file.",
        Data: new Dictionary<string, object?> { ["fileId"] = fileId, ["fhirId"] = fhirId });

    public static readonly Error NameRequired = Error.Validation("Questionnaire.NameRequired", "name", "Name is required.");

    public static readonly Error NameInvalid = Error.Validation("Questionnaire.NameInvalid", "name", "The name must not contain a NUL character.");

    public static readonly Error NameLength = Error.Validation(
        "Questionnaire.NameLength",
        "name",
        $"Name must not be longer than {Questionnaire.NameMaxLength} characters.");

    public static readonly Error UnknownUsage = Error.Validation(
        "Questionnaire.UnknownUsage",
        "usage",
        "The usage must be CaseDescription, Annotation, FollowUp or FinalAssessment.");

    public static readonly Error UnknownTextMode = Error.Validation(
        "Questionnaire.UnknownTextMode",
        "textMode",
        "The text mode must be AnswerList, Template or Summary.");

    public static readonly Error TemplateLanguageInvalid = Error.Validation(
        "Questionnaire.TemplateLanguageInvalid",
        "templates",
        "A template's language must be en, de or fr.");

    public static readonly Error TemplateLanguageTwice = Error.Validation(
        "Questionnaire.TemplateLanguageTwice",
        "templates",
        "Only one template per language.");

    public static readonly Error TemplateLength = Error.Validation(
        "Questionnaire.TemplateLength",
        "templates",
        $"A template must not be longer than {Questionnaire.TemplateMaxLength} characters.");

    public static readonly Error TemplateInvalid = Error.Validation(
        "Questionnaire.TemplateInvalid",
        "templates",
        "A template must not contain a NUL character.");

    public static readonly Error SortOrderInvalid = Error.Validation(
        "Questionnaire.SortOrderInvalid",
        "sortOrder",
        $"The order must be a whole number from 0 to {Questionnaire.SortOrderMax}.");

    public static readonly Error BodySiteInvalid = Error.Validation(
        "Questionnaire.BodySiteInvalid",
        "bodySites",
        "A body site is an ICD-O topography code such as C77 or C42.2.");

    public static readonly Error TooManyBodySites = Error.Validation(
        "Questionnaire.TooManyBodySites",
        "bodySites",
        $"At most {Questionnaire.MaxBodySites} body sites.");

    public static readonly Error RevisionConflict = Error.Conflict(
        "Questionnaire.RevisionConflict",
        "The questionnaire was changed by someone else since it was loaded. Load it again and repeat the change.");

    public static readonly Error UsageLinked = Error.Conflict(
        "Questionnaire.UsageLinked",
        "A community or group links this questionnaire for its usage. Remove the links before changing the usage.");

    public static readonly Error AlsoUsageInvalid = Error.Validation(
        "Questionnaire.AlsoUsageInvalid",
        "alsoUsages",
        "The additional usages can be Annotation, FollowUp or FinalAssessment.");

    public static Error UsageInUse(QuestionnaireUsage usage, int links) => new(
        ErrorType.Conflict,
        "Questionnaire.UsageInUse",
        $"{links} link(s) of communities or groups use this questionnaire for {usage}. Remove the links before the questionnaire stops serving that usage.",
        Data: new Dictionary<string, object?> { ["usage"] = usage.ToString(), ["links"] = links });
}
