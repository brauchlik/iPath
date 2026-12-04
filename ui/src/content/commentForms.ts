import type { CaseComment, CaseResponseRow, CommentFormVersion } from '../api/types';

// K1b: what a comment's answers look like on the page: the same rows CaseFormText draws for the case's own form (plain text, never HTML).
// The form of the version the answers were made on comes with the case (commentForms); a comment whose form is not listed shows no rows.
export function commentFormRows(comment: Pick<CaseComment, 'form' | 'postedOn'>, forms: readonly CommentFormVersion[] | undefined): CaseResponseRow[] {
  const answers = comment.form;
  const version = answers ? forms?.find((form) => form.versionId === answers.versionId) : undefined;
  if (!answers || !version) return [];
  return [{
    questionnaireId: version.questionnaireId,
    questionnaireName: version.name,
    versionId: version.versionId,
    versionNumber: version.versionNumber,
    versionStatus: 'Active',
    textMode: version.textMode,
    templates: version.templates,
    questionnaire: version.questionnaire,
    response: answers.response,
    savedOn: comment.postedOn,
  }];
}
