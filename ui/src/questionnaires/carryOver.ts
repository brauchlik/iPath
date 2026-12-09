import type { FhirCoding, FhirQuestionnaire, QuestionnaireItem, QuestionnaireResponse, ResponseAnswer, ResponseItem } from './fhir';

// UPDQ1: a stored response moves from a retired version of a form to its newer active version. The answers are carried over by `linkId` (stable between
// versions), item by item along the linkId path: a group's children are looked up inside the same group of the new version, the repeats of a repeating
// group each carry their own children. Nothing is dropped silently: whatever has an answer and cannot be put into the new version is listed with the
// question text of the OLD version. Pure logic, no browser.

export type DropReason = 'gone' | 'type' | 'repeats' | 'option';

export interface DroppedItem {
  linkId: string;
  // The question text of the old version (the stored response's own text, then the linkId, when the old form no longer says).
  text: string;
  reason: DropReason;
}

export interface CarryOverResult {
  response: QuestionnaireResponse;
  dropped: DroppedItem[];
}

// The inline answer options of a choice question, the part this module reads.
interface OptionItem extends QuestionnaireItem {
  answerOption?: { valueCoding?: FhirCoding }[];
}

const answered = (item: ResponseItem): boolean => (item.answer?.length ?? 0) > 0;

// Is there an answer anywhere in this response item (its own, its follow-ups, its children)?
function hasAnswerBelow(item: ResponseItem): boolean {
  return answered(item) || (item.item ?? []).some(hasAnswerBelow) || (item.answer ?? []).some((a) => (a.item ?? []).some(hasAnswerBelow));
}

const sameCoding = (a: FhirCoding, b: FhirCoding): boolean =>
  a.code !== undefined && b.code !== undefined ? a.code === b.code && (a.system === undefined || b.system === undefined || a.system === b.system) : a.display === b.display;

// A coded answer that the new version's (inline) option list of a closed choice question does not hold would show as an empty field: not carried over.
function optionsKeepAnswers(item: OptionItem, answers: readonly ResponseAnswer[]): boolean {
  if (item.type !== 'choice') return true;
  const options = (item.answerOption ?? []).flatMap((o) => (o.valueCoding ? [o.valueCoding] : []));
  if (options.length === 0) return true;
  return answers.every((a) => !a.valueCoding || options.some((o) => sameCoding(o, a.valueCoding!)));
}

function carry(oldItems: QuestionnaireItem[] | undefined, newItems: QuestionnaireItem[] | undefined, list: ResponseItem[] | undefined, dropped: DroppedItem[]): ResponseItem[] {
  const kept: ResponseItem[] = [];
  // How many response items of one linkId were met on this level (the repeats of a repeating group).
  const seen = new Map<string, number>();
  for (const item of list ?? []) {
    const before = oldItems?.find((q) => q.linkId === item.linkId);
    const now = newItems?.find((q) => q.linkId === item.linkId) as OptionItem | undefined;
    const count = (seen.get(item.linkId) ?? 0) + 1;
    seen.set(item.linkId, count);
    if (!hasAnswerBelow(item)) continue;
    const drop = (reason: DropReason) => dropAll(item, before, reason, dropped);
    if (!now) drop('gone');
    else if (before?.type !== undefined && now.type !== undefined && before.type !== now.type) drop('type');
    // An item that no longer repeats takes one answer, and one entry of its linkId: more than that is not carried over (never cut down silently).
    else if (!now.repeats && (count > 1 || (now.type !== 'group' && (item.answer?.length ?? 0) > 1))) drop('repeats');
    else if (!optionsKeepAnswers(now, item.answer ?? [])) drop('option');
    else {
      const copy: ResponseItem = { ...item };
      if (item.item) copy.item = carry(before?.item, now.item, item.item, dropped);
      if (item.answer) copy.answer = item.answer.map((a) => (a.item ? { ...a, item: carry(before?.item, now.item, a.item, dropped) } : a));
      kept.push(copy);
    }
  }

  return kept;
}

// An item that is not carried over: it is listed when it holds an answer itself, and so is every answered item below it (the answers lost with it).
function dropAll(item: ResponseItem, before: QuestionnaireItem | undefined, reason: DropReason, dropped: DroppedItem[]): void {
  if (answered(item)) dropped.push({ linkId: item.linkId, text: before?.text ?? item.text ?? item.linkId, reason });
  const below = [...(item.item ?? []), ...(item.answer ?? []).flatMap((a) => a.item ?? [])];
  for (const child of below) {
    if (hasAnswerBelow(child)) dropAll(child, before?.item?.find((q) => q.linkId === child.linkId), reason, dropped);
  }
}

export function carryOver(oldForm: Pick<FhirQuestionnaire, 'item'> | null | undefined, newForm: Pick<FhirQuestionnaire, 'item'> | null | undefined, response: QuestionnaireResponse): CarryOverResult {
  const dropped: DroppedItem[] = [];
  const item = carry(oldForm?.item, newForm?.item, response.item, dropped);
  return { response: { ...response, item }, dropped };
}
