import { getCaseResponses, getGroupForms } from '../api/content';
import { hasAnswers, parseResponse } from './sanitizeResponse';

// WIZ4b (R25b, not built yet: the body-site change note (project archive)): would saving a new body site switch the case's questionnaire?
// The wizard's rule decides: after a site change the form shown is the first of the forms the new site matches (GET /api/groups/{id}/forms, nearest
// ICD-O level, admin order), and an answered form the new site does not offer is dropped when the wizard saves that page (a form with no match stays only
// while nothing else is offered: R4'). This function is the edit page's copy of that decision, without dropping anything:
//   - no answers on the case: never a change (the questionnaire simply follows the new site);
//   - every answered questionnaire is still offered by the new site: no change (nothing is lost, the form stays);
//   - the new site offers no form at all: no change (the answered form stays, as in the wizard);
//   - otherwise (the new site offers other forms and an answered form is not among them): the questionnaire would change, the edit page refuses.
export function wouldChangeQuestionnaire(answered: readonly string[], offered: readonly { questionnaireId: string }[]): boolean {
  if (answered.length === 0 || offered.length === 0) return false;
  return answered.some((id) => !offered.some((form) => form.questionnaireId === id));
}

// The check the edit page makes before it writes anything (nothing is written here): the case's answers and the forms the new site (null: none) offers.
// `refusal` is the message key (the change is refused, or the forms could not be asked while answers exist); `leaving` are the questionnaires of the case
// that hold no answers and that the new site does not offer: an empty response goes with the change, as the wizard drops it when its page is left
// (null: the forms could not be asked and nothing depends on them, so nothing is dropped).
export async function checkSiteChange(details: { id: string; groupId: string }, code: string | null): Promise<{ refusal: string } | { leaving: string[] | null }> {
  const rows = await getCaseResponses(details.id);
  if (!rows.ok) return { refusal: 'shell.caseEdit.bodySiteCheckFailed' };
  const answered = rows.data.filter((row) => hasAnswers(parseResponse(row.response))).map((row) => row.questionnaireId);
  const forms = await getGroupForms(details.groupId, code ?? '');
  if (!forms.ok) return answered.length > 0 ? { refusal: 'shell.caseEdit.bodySiteCheckFailed' } : { leaving: null };
  if (wouldChangeQuestionnaire(answered, forms.data.forms)) return { refusal: 'shell.caseEdit.bodySiteRefused' };
  const offered = new Set(forms.data.forms.map((form) => form.questionnaireId));
  return { leaving: rows.data.filter((row) => !answered.includes(row.questionnaireId) && !offered.has(row.questionnaireId)).map((row) => row.questionnaireId) };
}
