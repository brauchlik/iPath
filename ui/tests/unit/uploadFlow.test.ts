import { describe, expect, it, vi } from 'vitest';
import type { ApiResult } from '../../src/api/http';
import { peekQuestionnaire, sendVersion } from '../../src/questionnaires/uploadFlow';

// The new-version flow behind the FHIR-id dialog (mockup 16, checklist 8).
type Added = { number: number; itemCount: number; idRewritten: boolean };
const mismatch: ApiResult<Added> = {
  ok: false, status: 409, code: 'Questionnaire.FhirIdMismatch', errors: {}, extensions: { fileId: 'other-id', fhirId: 'this-id' },
};
const added: ApiResult<Added> = { ok: true, status: 201, data: { number: 3, itemCount: 9, idRewritten: true } };

describe('sendVersion', () => {
  it('sendVersion_OtherFhirId_AsksWithBothIds', async () => {
    const send = vi.fn().mockResolvedValue(mismatch);

    expect(await sendVersion(send)).toEqual({ kind: 'mismatch', fileId: 'other-id', fhirId: 'this-id' });
    expect(send).toHaveBeenCalledWith(false);
  });

  it('sendVersion_ImportAnyway_SendsAgainWithTheFlagAndAdds', async () => {
    const send = vi.fn().mockResolvedValueOnce(mismatch).mockResolvedValueOnce(added);

    await sendVersion(send);
    const step = await sendVersion(send, true);

    expect(send).toHaveBeenLastCalledWith(true);
    expect(step).toEqual({ kind: 'added', number: 3, idRewritten: true });
  });

  it('sendVersion_SameId_AddsWithoutAsking', async () => {
    expect(await sendVersion(vi.fn().mockResolvedValue({ ...added, data: { number: 2, itemCount: 1, idRewritten: false } })))
      .toEqual({ kind: 'added', number: 2, idRewritten: false });
  });

  it.each([
    [{ ok: false, status: 400, code: 'Questionnaire.NotJson', errors: {} }],
    [{ ok: false, status: 409, code: 'Questionnaire.FhirIdMismatch', errors: {} }],
    [{ ok: false, status: 0, code: null, errors: {} }],
  ] as ApiResult<Added>[][])('sendVersion_OtherFailure_IsReportedNotAsked %#', async (failure) => {
    expect((await sendVersion(vi.fn().mockResolvedValue(failure))).kind).toBe('failed');
  });

  it('sendVersion_MismatchEvenWithImportAnyway_IsAFailureNotASecondDialog', async () => {
    expect((await sendVersion(vi.fn().mockResolvedValue(mismatch), true)).kind).toBe('failed');
  });
});

describe('peekQuestionnaire', () => {
  it.each([
    ['{"resourceType":"Questionnaire","id":"Lymph-CD","title":"Lymph"}', { id: 'lymph-cd', title: 'Lymph' }],
    ['{"resourceType":"Questionnaire"}', { id: '', title: '' }],
    ['{"resourceType":"Patient","id":"x"}', null],
    ['not json', null],
    ['[]', null],
  ])('peekQuestionnaire_File_GivesIdAndTitle %#', async (content, expected) => {
    expect(await peekQuestionnaire(new Blob([content]))).toEqual(expected);
  });
});
