import type { ApiFailure, ApiResult } from '../api/http';
import type { LinkChoice, LinkedQuestionnaire, LinkInput, QuestionnaireLinks, UsageLinks } from '../api/questionnaireLinks';
import { usages, type QuestionnaireUsage } from '../api/questionnaires';

// The editable copy of the links of one owner, per usage. A group that inherits a usage has `inherits` and an empty list.
export interface LinkRow {
  questionnaireId: string;
  name: string;
  active: boolean;
  currentVersion: number;
  bodySites: string[];
  bodySiteFilter: string[];
}

export interface UsageDraft {
  inherits: boolean;
  links: LinkRow[];
}

export type LinkDraft = Record<QuestionnaireUsage, UsageDraft>;

const rowOf = (link: LinkedQuestionnaire): LinkRow => ({
  questionnaireId: link.questionnaireId,
  name: link.name,
  active: link.active,
  currentVersion: link.currentVersion,
  bodySites: [...link.bodySites],
  bodySiteFilter: [...(link.bodySiteFilter ?? [])],
});

export const draftOf = (view: QuestionnaireLinks): LinkDraft =>
  Object.fromEntries(usages.map((usage) => {
    const entry = view.usages.find((u) => u.usage === usage);
    const inherits = entry?.inherits === true;
    return [usage, { inherits, links: inherits ? [] : (entry?.links ?? []).map(rowOf) }];
  })) as LinkDraft;

// What a PUT sends for one usage: an inheriting group sends nothing (an empty list goes back to inherited).
export const inputsOf = (usage: UsageDraft, withFilter: boolean): LinkInput[] =>
  usage.inherits ? [] : usage.links.map((row) => {
    const input: LinkInput = { questionnaireId: row.questionnaireId };
    if (withFilter) input.bodySiteFilter = row.bodySiteFilter.length ? row.bodySiteFilter : null;
    return input;
  });

export function changedUsages(draft: LinkDraft, saved: LinkDraft, withFilter: boolean): QuestionnaireUsage[] {
  return usages.filter((usage) => JSON.stringify(inputsOf(draft[usage], withFilter)) !== JSON.stringify(inputsOf(saved[usage], withFilter)));
}

export const unlinkedChoices = (choices: LinkChoice[], links: LinkRow[]): LinkChoice[] =>
  choices.filter((choice) => !links.some((row) => row.questionnaireId === choice.id));

export const withAdded = (usage: UsageDraft, choice: LinkChoice): UsageDraft => ({
  ...usage,
  links: [...usage.links, {
    questionnaireId: choice.id, name: choice.name, active: true, currentVersion: choice.currentVersion,
    bodySites: [...choice.bodySites], bodySiteFilter: [],
  }],
});

export const withRemoved = (usage: UsageDraft, index: number): UsageDraft => ({ ...usage, links: usage.links.filter((_, i) => i !== index) });

export function withMoved(usage: UsageDraft, index: number, by: -1 | 1): UsageDraft {
  const target = index + by;
  if (target < 0 || target >= usage.links.length) return usage;
  const links = [...usage.links];
  [links[index], links[target]] = [links[target]!, links[index]!];
  return { ...usage, links };
}

export const withRow = (usage: UsageDraft, index: number, patch: Partial<LinkRow>): UsageDraft => ({
  ...usage,
  links: usage.links.map((row, i) => (i === index ? { ...row, ...patch } : row)),
});

// Override starts from a copy of the inherited list. The server refuses to newly link an inactive questionnaire, and a group has no filters.
export const overrideFrom = (inherited: LinkedQuestionnaire[]): UsageDraft => ({
  inherits: false,
  links: inherited.filter((link) => link.active).map((link) => ({ ...rowOf(link), bodySiteFilter: [] })),
});

export const droppedInactive = (inherited: LinkedQuestionnaire[]): number => inherited.filter((link) => !link.active).length;

export const inheritedUsage = (): UsageDraft => ({ inherits: true, links: [] });

export type ChainOutcome =
  | { ok: true; view: QuestionnaireLinks }
  | { ok: false; failure: ApiFailure; view: QuestionnaireLinks | null };

// The owner's settings version is shared and every PUT moves it: one call after the other, each with the version the previous answer
// returned. Stops at the first refusal; `view` is then the last answer that did succeed (null when none).
export async function chainPuts(
  put: (version: number, usage: QuestionnaireUsage, links: LinkInput[]) => Promise<ApiResult<QuestionnaireLinks>>,
  start: QuestionnaireLinks,
  changes: { usage: QuestionnaireUsage; links: LinkInput[] }[],
): Promise<ChainOutcome> {
  let view = start;
  let answered = false;
  for (const change of changes) {
    const result = await put(view.version, change.usage, change.links);
    if (!result.ok) return { ok: false, failure: result, view: answered ? view : null };
    view = result.data;
    answered = true;
  }

  return { ok: true, view };
}

export const usageOf = (view: QuestionnaireLinks, usage: QuestionnaireUsage): UsageLinks | undefined => view.usages.find((u) => u.usage === usage);
