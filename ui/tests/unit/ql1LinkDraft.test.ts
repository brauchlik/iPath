import { describe, expect, it, vi } from 'vitest';
import type { ApiResult } from '../../src/api/http';
import type { LinkedQuestionnaire, QuestionnaireLinks } from '../../src/api/questionnaireLinks';
import {
  chainPuts, changedUsages, draftOf, inputsOf, overrideFrom, unlinkedChoices, withAdded, withMoved, withRemoved,
  type UsageDraft,
} from '../../src/questionnaires/linkDraft';

// QL1: the editable copy of the links and the chained save (api-for-ui.md §7l).
const link = (id: string, over: Partial<LinkedQuestionnaire> = {}): LinkedQuestionnaire => ({
  questionnaireId: id, name: `Form ${id}`, active: true, currentVersion: 2, bodySites: ['C77'], bodySiteFilter: null, ...over,
});
const view = (over: Partial<QuestionnaireLinks['usages'][number]> = {}, version = 5): QuestionnaireLinks => ({
  version,
  usages: (['CaseDescription', 'Annotation', 'FollowUp', 'FinalAssessment'] as const).map((usage) => ({
    usage, links: [], inherits: null, inheritedLinks: null, choices: [], ...(usage === 'CaseDescription' ? over : {}),
  })),
});
const ok = (data: QuestionnaireLinks): ApiResult<QuestionnaireLinks> => ({ ok: true, status: 200, data });

describe('link draft', () => {
  it('withMoved_DownAndUp_SwapsNeighboursAndStopsAtTheEnds', () => {
    const usage: UsageDraft = draftOf(view({ links: [link('a'), link('b'), link('c')] })).CaseDescription;

    const down = withMoved(usage, 0, 1);
    expect(down.links.map((l) => l.questionnaireId)).toEqual(['b', 'a', 'c']);
    expect(withMoved(down, 2, 1)).toBe(down);
    expect(withMoved(down, 0, -1)).toBe(down);
    expect(withMoved(down, 2, -1).links.map((l) => l.questionnaireId)).toEqual(['b', 'c', 'a']);
  });

  it('withRemoved_OneRow_KeepsTheOrderOfTheRest', () => {
    const usage = draftOf(view({ links: [link('a'), link('b'), link('c')] })).CaseDescription;

    expect(withRemoved(usage, 1).links.map((l) => l.questionnaireId)).toEqual(['a', 'c']);
  });

  it('withAdded_Choice_AppendsAnActiveRowWithTheActiveVersionAndNoFilter', () => {
    const usage = draftOf(view()).CaseDescription;

    const next = withAdded(usage, { id: 'x', name: 'X', currentVersion: 3, bodySites: ['C42'] });

    expect(next.links).toEqual([{ questionnaireId: 'x', name: 'X', active: true, currentVersion: 3, bodySites: ['C42'], bodySiteFilter: [] }]);
  });

  it('unlinkedChoices_LinkedOnes_AreNotOffered', () => {
    const choices = [{ id: 'a', name: 'A', currentVersion: 1, bodySites: [] }, { id: 'b', name: 'B', currentVersion: 1, bodySites: [] }];

    expect(unlinkedChoices(choices, draftOf(view({ links: [link('a')] })).CaseDescription.links).map((c) => c.id)).toEqual(['b']);
  });

  it('overrideFrom_Inherited_CopiesActiveOnesInOrderAndDropsInactiveAndFilters', () => {
    const copy = overrideFrom([link('a', { bodySiteFilter: ['C77'] }), link('b', { active: false }), link('c')]);

    expect(copy.inherits).toBe(false);
    expect(copy.links.map((l) => l.questionnaireId)).toEqual(['a', 'c']);
    expect(copy.links[0]).toMatchObject({ bodySiteFilter: [] });
  });

  it('inputsOf_CommunityWithAndWithoutFilter_SendsNullForNoFilterAndNothingForGroups', () => {
    const usage = draftOf(view({ links: [link('a', { bodySiteFilter: ['C77'] }), link('b')] })).CaseDescription;

    expect(inputsOf(usage, true)).toEqual([
      { questionnaireId: 'a', bodySiteFilter: ['C77'] },
      { questionnaireId: 'b', bodySiteFilter: null },
    ]);
    expect(inputsOf(usage, false).every((input) => !('bodySiteFilter' in input))).toBe(true);
    expect(inputsOf({ inherits: true, links: [] }, false)).toEqual([]);
  });

  it('changedUsages_OnlyTheEditedUsage_IsListed', () => {
    const saved = draftOf(view({ links: [link('a')] }));
    expect(changedUsages(saved, saved, true)).toEqual([]);

    const edited = { ...saved, CaseDescription: withMoved(withAdded(saved.CaseDescription, { id: 'b', name: 'B', currentVersion: 1, bodySites: [] }), 1, -1) };
    expect(changedUsages(edited, saved, true)).toEqual(['CaseDescription']);
  });

  it('changedUsages_GroupBackToInherited_CountsAsAChange', () => {
    const saved = draftOf(view({ links: [link('a')], inherits: false, inheritedLinks: [link('z')] }));
    const edited = { ...saved, CaseDescription: { inherits: true, links: [] } };

    expect(changedUsages(edited, saved, false)).toEqual(['CaseDescription']);
  });
});

describe('chainPuts', () => {
  it('chainPuts_SeveralUsages_SendsOneAfterTheOtherEachWithTheVersionOfThePreviousAnswer', async () => {
    const sent: { version: number; usage: string }[] = [];
    const put = vi.fn((version: number, usage: string) => {
      sent.push({ version, usage });
      return Promise.resolve(ok(view({}, version + 1)));
    });

    const outcome = await chainPuts(put, view({}, 5), [
      { usage: 'CaseDescription', links: [] }, { usage: 'FollowUp', links: [] }, { usage: 'Annotation', links: [] },
    ]);

    expect(sent).toEqual([{ version: 5, usage: 'CaseDescription' }, { version: 6, usage: 'FollowUp' }, { version: 7, usage: 'Annotation' }]);
    expect(outcome.ok && outcome.view.version).toBe(8);
  });

  it('chainPuts_SecondIsRefused_StopsAndKeepsTheLastAnswer', async () => {
    const put = vi.fn()
      .mockResolvedValueOnce(ok(view({}, 6)))
      .mockResolvedValueOnce({ ok: false, status: 409, code: 'Conflict.Concurrency', errors: {} });

    const outcome = await chainPuts(put, view({}, 5), [
      { usage: 'CaseDescription', links: [] }, { usage: 'Annotation', links: [] }, { usage: 'FollowUp', links: [] },
    ]);

    expect(put).toHaveBeenCalledTimes(2);
    expect(!outcome.ok && outcome.failure.code).toBe('Conflict.Concurrency');
    expect(!outcome.ok && outcome.view?.version).toBe(6);
  });

  it('chainPuts_FirstIsRefused_HasNoView', async () => {
    const put = vi.fn().mockResolvedValue({ ok: false, status: 400, code: 'QuestionnaireLink.Duplicate', errors: {} });

    const outcome = await chainPuts(put, view({}, 5), [{ usage: 'CaseDescription', links: [] }]);

    expect(!outcome.ok && outcome.view).toBeNull();
  });
});
