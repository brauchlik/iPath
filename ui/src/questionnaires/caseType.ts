import { allItems, type FhirQuestionnaire, type QuestionnaireResponse, type ResponseItem } from './fhir';

// W1 (the architect, 6 Nov): the General form asks the case type; its answer writes through to the case's own case type field, and lists and
// filters read that field, never form answers. The item is the one with this linkId, anywhere in the form. Its answer is a coding
// (the code) or a string; the code is what the case stores, so the form's codes are the codes of the wizard's chips (biopsy, cytology,
// resection, secondOpinion) or any other code up to 50 characters.
export const caseTypeLinkId = 'case-type';

const maxLength = 50;

export const hasCaseTypeItem = (form: Pick<FhirQuestionnaire, 'item'> | null | undefined): boolean => allItems(form).some((item) => item.linkId === caseTypeLinkId);

export function caseTypeFromResponse(response: QuestionnaireResponse | null | undefined): string | null {
  const find = (items: ResponseItem[] | undefined): ResponseItem | undefined => {
    for (const item of items ?? []) {
      if (item.linkId === caseTypeLinkId) return item;
      const inner = find([...(item.item ?? []), ...(item.answer ?? []).flatMap((a) => a.item ?? [])]);
      if (inner) return inner;
    }

    return undefined;
  };
  const answer = find(response?.item)?.answer?.[0];
  const code = (answer?.valueCoding?.code ?? answer?.valueString ?? '').trim();
  return code !== '' && code.length <= maxLength ? code : null;
}
