using iPath.Domain.Common;

namespace iPath.Domain.Cases;

// K1b: what the author of a comment answered in the comment's form, one row per comment and questionnaire, linked to the questionnaire
// VERSION it was made on. Separate from QuestionnaireResponse: that table belongs to the case (its checks read it by case). Json is
// untrusted text exactly as the client sent it, shown only through the UI's LhcForm and responseToText, never as HTML. It lives and
// dies with its comment: a tombstone removes it, the content import writes none.
public sealed class CommentResponse : AuditableEntity
{
    // Comment forms are short: much lower than a case's form (QuestionnaireResponse.MaxBytes), because the case read carries every visible one.
    public const int MaxBytes = 32 * 1024;

    private CommentResponse(Guid id, Guid commentId, Guid questionnaireId, Guid versionId, string json) : base(id)
    {
        CommentId = commentId;
        QuestionnaireId = questionnaireId;
        VersionId = versionId;
        Json = json;
    }

    public Guid CommentId { get; private set; }

    public Guid QuestionnaireId { get; private set; }

    public Guid VersionId { get; private set; }

    public string Json { get; private set; }

    public static CommentResponse Create(Guid id, Guid commentId, Guid questionnaireId, Guid versionId, string json) =>
        new(id, commentId, questionnaireId, versionId, json);

    // True when the answers changed. The version stays: an edit never moves a response to another version.
    public bool Replace(string json)
    {
        if (json == Json)
        {
            return false;
        }

        Json = json;
        return true;
    }
}
